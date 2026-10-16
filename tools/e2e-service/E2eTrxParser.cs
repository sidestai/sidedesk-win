using System.Globalization;
using System.Xml.Linq;

namespace SideDesk.E2eService;

/// <summary>
/// TRX（Visual Studio 测试结果 XML）解析：计数 + 失败用例明细。
/// <para>
/// 为什么不用 <c>dotnet test</c> 的控制台汇总做唯一判据：汇总行**随 locale 变**
/// （中文「失败: / 通过:」、英文「Failed: / Passed:」），按它写死解析在换语言环境时静默失准。
/// TRX 是结构化、语言无关的产物，作主判据；控制台汇总仅作 TRX 缺失时的兜底
/// （构建失败/未产出 TRX 时仍要能给出结论，而不是留一个「0/0/0」的假绿）。
/// </para>
/// </summary>
internal static class E2eTrxParser
{
    /// <summary>解析一份 TRX 文件；文件不存在或不可读时返回 null（调用方回退到控制台汇总）。</summary>
    public static (E2eCounters Counters, List<E2eFailedTest> Failed) ParseFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return (E2eCounters.Empty, new List<E2eFailedTest>());

            using var stream = File.OpenRead(path);
            var doc = XDocument.Load(stream);
            return ParseDocument(doc);
        }
        catch (Exception ex)
        {
            // TRX 半写/损坏不应让整个作业判红——计数由控制台兜底，明细为空
            Console.Error.WriteLine($"[trx] 解析失败 {path}: {ex.Message}");
            return (E2eCounters.Empty, new List<E2eFailedTest>());
        }
    }

    /// <summary>解析 TRX 文档（按 local-name 匹配，不依赖 2010 命名空间前缀）。</summary>
    internal static (E2eCounters Counters, List<E2eFailedTest> Failed) ParseDocument(XDocument doc)
    {
        var counters = E2eCounters.Empty;
        var countersEl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Counters");
        if (countersEl != null)
        {
            counters = new E2eCounters(
                Attr(countersEl, "total"),
                Attr(countersEl, "passed"),
                Attr(countersEl, "failed"),
                Attr(countersEl, "notExecuted") + Attr(countersEl, "skipped"));
        }

        var failed = new List<E2eFailedTest>();
        foreach (var result in doc.Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
        {
            var outcome = (string?)result.Attribute("outcome");
            if (!string.Equals(outcome, "Failed", StringComparison.OrdinalIgnoreCase)) continue;

            var name = (string?)result.Attribute("testName") ?? "(未知用例)";
            var message = result.Descendants().FirstOrDefault(e => e.Name.LocalName == "Message")?.Value?.Trim();
            failed.Add(new E2eFailedTest(name, string.IsNullOrEmpty(message) ? "(无消息)" : message));
        }

        // TRX 的 notExecuted 不含 skipped 时，用 total - executed 兜底（不同 vstest 版本字段有出入）
        if (counters.Skipped == 0 && counters.Total > 0 && countersEl != null)
        {
            var executed = Attr(countersEl, "executed");
            if (executed > 0 && executed < counters.Total)
                counters = counters with { Skipped = counters.Total - executed };
        }

        return (counters, failed);
    }

    private static int Attr(XElement el, string name)
        => int.TryParse((string?)el.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 0;

    /// <summary>
    /// 从 <c>dotnet test</c> 控制台输出兜底提取计数：匹配带冒号的「总计/合计 total」行，
    /// 中英环境都认（<c>失败: 2，通过: 138 … 总计: 140</c> / <c>Failed: 2, Passed: 138 … Total: 140</c>）。
    /// 提取不到返回 null——不编造计数。
    /// </summary>
    public static E2eCounters? ParseConsoleSummary(string stdout)
    {
        if (string.IsNullOrEmpty(stdout)) return null;
        int? total = null, passed = null, failed = null, skipped = null;
        foreach (var line in stdout.Split('\n'))
        {
            var l = line.Trim();
            if (!l.Contains(':') && !l.Contains('：')) continue;
            total ??= Extract(l, "总计", "合计", "total");
            passed ??= Extract(l, "通过", "passed");
            failed ??= Extract(l, "失败", "failed");
            skipped ??= Extract(l, "跳过", "skipped");
        }
        if (total is null && passed is null && failed is null) return null;
        return new E2eCounters(total ?? 0, passed ?? 0, failed ?? 0, skipped ?? 0);
    }

    private static int? Extract(string line, params string[] labels)
    {
        foreach (var label in labels)
        {
            // 扫**每一个**出现位置，不是只取首个：汇总行形如
            // 「失败!  - 失败: 2，通过: 138 ...」——标签「失败」的首次出现落在前缀「失败!」上，
            // 后面没有数字；只看首个会把这条合法汇总判成「提取不到」（SelfTest 用例 3 抓到过）。
            var from = 0;
            while (from < line.Length)
            {
                var idx = line.IndexOf(label, from, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) break;
                var rest = line[(idx + label.Length)..].TrimStart();
                if (rest.StartsWith(':') || rest.StartsWith('：')) rest = rest[1..].TrimStart();
                var digits = new string(rest.TakeWhile(char.IsDigit).ToArray());
                if (digits.Length > 0) return int.Parse(digits, CultureInfo.InvariantCulture);
                from = idx + label.Length;   // 该处无数字，找下一处
            }
        }
        return null;
    }
}

/// <summary>
/// 解析器自检（<c>--self-test</c>）：TRX 与 locale 无关的计数/明细提取是服务的主判据，
/// 判据写坏的表现恰好是「今天没有失败用例」——与真全绿外观相同。故用内嵌夹具做阳性对照，
/// 不依赖 dotnet test 产物（与仓库门禁脚本的 SelfTest 同规矩）。
/// </summary>
internal static class E2eTrxParserSelfTest
{
    /// <summary>跑全部用例；返回 (通过数, 失败描述列表)。</summary>
    public static (int Passed, List<string> Failures) Run()
    {
        var failures = new List<string>();
        var passed = 0;

        void Check(string name, bool ok, string? detail = null)
        {
            if (ok) passed++;
            else failures.Add(detail is null ? name : name + " => " + detail);
        }

        // 用例 1：含失败用例的 TRX（中英无关的 outcome 判据）
        const string trxWithFailure = """
<?xml version="1.0" encoding="UTF-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <ResultSummary outcome="Failed">
    <Counters total="3" executed="3" passed="1" failed="1" notExecuted="1" />
  </ResultSummary>
  <Results>
    <UnitTestResult testName="A.Pass" outcome="Passed" />
    <UnitTestResult testName="A.Fail" outcome="Failed">
      <Output><ErrorInfo><Message>断言失败：期望 1 实得 2</Message></ErrorInfo></Output>
    </UnitTestResult>
    <UnitTestResult testName="A.Skip" outcome="NotExecuted" />
  </Results>
</TestRun>
""";
        var (c1, f1) = E2eTrxParser.ParseDocument(System.Xml.Linq.XDocument.Parse(trxWithFailure));
        Check("TRX total", c1.Total == 3, $"got {c1.Total}");
        Check("TRX passed", c1.Passed == 1, $"got {c1.Passed}");
        Check("TRX failed", c1.Failed == 1, $"got {c1.Failed}");
        Check("TRX notExecuted", c1.Skipped == 1, $"got {c1.Skipped}");
        Check("TRX failed detail count", f1.Count == 1, $"got {f1.Count}");
        Check("TRX failed detail name", f1.Count == 1 && f1[0].Name == "A.Fail");
        Check("TRX failed detail message", f1.Count == 1 && f1[0].Message.Contains("断言失败"));

        // 用例 2：全绿 TRX —— failed 必须为 0（防止把「没有失败」误报成失败）
        const string trxAllPass = """
<?xml version="1.0" encoding="UTF-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" notExecuted="0" /></ResultSummary>
  <Results><UnitTestResult testName="B.Pass" outcome="Passed" /></Results>
</TestRun>
""";
        var (c2, f2) = E2eTrxParser.ParseDocument(System.Xml.Linq.XDocument.Parse(trxAllPass));
        Check("全绿 failed=0", c2.Failed == 0 && f2.Count == 0, $"failed={c2.Failed} details={f2.Count}");

        // 用例 3：控制台汇总兜底——中英两种 locale 都要认
        var zh = E2eTrxParser.ParseConsoleSummary("失败!  - 失败:     2，通过:   138，已跳过:  0，总计:   140，持续时间: 39 s");
        Check("中文汇总 total", zh?.Total == 140, $"got {zh?.Total}");
        Check("中文汇总 passed", zh?.Passed == 138, $"got {zh?.Passed}");
        Check("中文汇总 failed", zh?.Failed == 2, $"got {zh?.Failed}");
        var en = E2eTrxParser.ParseConsoleSummary("Failed!  - Failed:     1, Passed:   146, Skipped:     0, Total:   147, Duration: 1 m 54 s");
        Check("英文汇总 total", en?.Total == 147, $"got {en?.Total}");
        Check("英文汇总 passed", en?.Passed == 146, $"got {en?.Passed}");
        Check("英文汇总 failed", en?.Failed == 1, $"got {en?.Failed}");
        var inconclusive = E2eTrxParser.ParseConsoleSummary("一段没有任何汇总行的输出");
        Check("无汇总行返回 null", inconclusive is null, $"got {inconclusive}");

        // 用例 4：缺文件不抛、返回空（TRX 半写时服务要靠控制台兜底而不是崩）
        var (c4, f4) = E2eTrxParser.ParseFile(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".trx"));
        Check("缺文件返回空", c4.Total == 0 && f4.Count == 0);

        return (passed, failures);
    }
}
