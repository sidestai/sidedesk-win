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
            var idx = line.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var rest = line[(idx + label.Length)..].TrimStart();
            if (rest.StartsWith(':') || rest.StartsWith('：')) rest = rest[1..].TrimStart();
            var digits = new string(rest.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length > 0) return int.Parse(digits, CultureInfo.InvariantCulture);
        }
        return null;
    }
}
