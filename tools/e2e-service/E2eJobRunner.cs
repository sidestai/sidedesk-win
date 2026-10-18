using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace SideDesk.E2eService;

/// <summary>创建作业的入参（来自 <c>POST /run</c>）。</summary>
/// <summary>
/// 创建作业的入参（来自 <c>POST /run</c>）。
/// <para><b>Target</b>：跑哪个测试程序集——`integration`（默认，tests/SideDesk.IntegrationTests）
/// 或 `e2e-named`（tests/SideDesk.Tests 里 E2E 命名的真进程用例）。E2E 规范要求全部 E2E 经服务跑，
/// 只覆盖集成程序集会让「所有 E2E」名不副实，故这里显式给出目标选择（不接受任意路径——只认白名单）。</para>
/// </summary>
public sealed record E2eRunRequest(string? Suite, string? Filter, bool? NoBuild, string? Configuration, bool? Ci, string? Target);

/// <summary>
/// 作业队列与执行器：**串行单车道**——同一时刻只跑一个作业。
///
/// <para><b>为什么必须串行</b>：集成档含桌面独占用例（<c>Resource=Desktop</c>：AppBar 注册 / Z 序 /
/// 全局钩子 / 全屏让位），桌面资源全机独占；并发跑会互踩（与 TestKit 的
/// <c>E2eScheduler</c>/#707 同语义）。阶梯③节点是单机兜底档，串行也符合「一个接一个」的使用方式。
/// 服务层不做队列上限——排队的作业是显式请求，靠 <c>GET /jobs</c> 可见。</para>
///
/// <para><b>为什么先构建解决方案再测试</b>（与 verify.yml 集成档同口径，2026-10-10 CI 实证）：
/// 集成档断言 <c>modules/PomodoroSidecar/*.exe</c> 与 <c>resources/ui/cards/*.yaml</c> 随包存在，
/// 而这些产物来自**独立项目**（其 OutputPath 直接落主工程 bin）——只构建测试项目**带不出**它们。
/// 故默认先 <c>dotnet build SideDesk.slnx</c>，再 <c>dotnet test --no-build</c>。</para>
///
/// <para><b>取消</b>：终止整个进程树（dotnet → vstest → testhost → 被测 SideDesk 及其子进程），
/// 避免残留——testhost 被 kill 时 Reaper 作业兜底，但进程树 kill 是更外层的确定性回收。</para>
/// </summary>
public sealed class E2eJobRunner
{
    private readonly E2eServiceOptions _options;
    private readonly ConcurrentDictionary<string, E2eJob> _jobs = new();
    private readonly SemaphoreSlim _lane = new(1, 1);

    public E2eJobRunner(E2eServiceOptions options) => _options = options;

    /// <summary>全部作业（按入队时间升序）。</summary>
    public IReadOnlyList<E2eJobView> List()
        => _jobs.Values.OrderBy(j => j.QueuedUtc).Select(j => j.ToView()).ToList();

    /// <summary>按 id 取作业快照；不存在返回 null。</summary>
    public E2eJobView? Get(string id) => _jobs.TryGetValue(id, out var j) ? j.ToView() : null;

    /// <summary>请求取消一个作业（排队中或运行中）。</summary>
    public bool Cancel(string id)
    {
        if (!_jobs.TryGetValue(id, out var job)) return false;
        try { job.Cts.Cancel(); return true; }
        catch (ObjectDisposedException) { return false; }
    }

    /// <summary>
    /// 入队并**同步等待**执行完成（HTTP 请求保持到作业结束）。
    /// 调用方是 <c>POST /run</c>：为了让远程触发拿到终态结果，这里不返回 202 而是一直等到完成
    /// （超长套件由客户端 HTTP 超时自行决定；作业本身跑在独立任务里，客户端断开也继续跑完落盘）。
    /// </summary>
    public async Task<E2eJobView> RunAsync(E2eRunRequest req, CancellationToken httpAborted)
    {
        var suite = NormalizeSuite(req.Suite);
        var noBuild = req.NoBuild ?? false;
        var configuration = string.IsNullOrWhiteSpace(req.Configuration) ? _options.Configuration : req.Configuration!;
        var ci = req.Ci ?? true;   // 默认与 GitHub Actions 同口径；attended 桌面可显式传 false

        var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var jobDir = Path.Combine(_options.WorkDir, id);
        var (project, targetFilter) = ResolveTarget(req.Target);
        // 过滤 = 目标圈定片段（必选）+ 档位/调用方追加片段（可选），以 & 连接
        var filterParts = new List<string> { targetFilter };
        filterParts.AddRange(BuildFilterParts(suite, req.Filter));
        var filter = string.Join('&', filterParts);
        var solution = Path.Combine(_options.RepoRoot, "SideDesk.slnx");

        var buildArgs = new List<string> { "build", solution, "-c", configuration, "--nologo" };
        var testArgs = new List<string> { "test", project, "-c", configuration,
            "--logger", "trx;LogFileName=results.trx", "--results-directory", jobDir, "--no-build" };
        if (!string.IsNullOrEmpty(filter)) { testArgs.Add("--filter"); testArgs.Add(filter); }

        var commandLine = (noBuild ? "" :
            _options.DotNetPath + " " + string.Join(' ', buildArgs.Select(QuoteIfNeeded)) + "  &&  ")
            + _options.DotNetPath + " " + string.Join(' ', testArgs.Select(QuoteIfNeeded));
        var job = new E2eJob(id, suite, filter, noBuild, configuration, jobDir, commandLine) { CiMode = ci };
        _jobs[id] = job;

        // 作业本体跑在独立任务：即便客户端 HTTP 断开（httpAborted 触发），也让它跑完落盘——
        // 「触发了测试但拿不到结果」比「一直等到结束」更糟（结果落盘后可用 GET /jobs/{id} 补取）。
        _ = Task.Run(async () =>
        {
            await _lane.WaitAsync().ConfigureAwait(false);
            try
            {
                if (job.Cts.IsCancellationRequested) { job.Finish(E2eJobStatus.Canceled, null, E2eCounters.Empty, null, "排队期间被取消"); return; }
                job.MarkRunning();
                await ExecuteAsync(job, buildArgs, testArgs).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                job.Finish(E2eJobStatus.Failed, null, E2eCounters.Empty, null, ex.Message);
            }
            finally
            {
                _lane.Release();
            }
        });

        // 等终态信号；**刻意不观察 httpAborted**——客户端断开时作业继续跑完落盘，
        // 结果可用 GET /jobs/{id} 补取（参数保留在签名里是为将来可能的「断开即取消」开关）
        await job.Completion.Task.ConfigureAwait(false);
        return job.ToView();
    }

    /// <summary>先构建解决方案（noBuild 时跳过），再 dotnet test --no-build。构建失败即判红、不再跑测试。</summary>
    private async Task ExecuteAsync(E2eJob job, IReadOnlyList<string> buildArgs, IReadOnlyList<string> testArgs)
    {
        if (buildArgs.Count > 0)
        {
            var buildExit = await RunProcessAsync(job, buildArgs, logName: "build").ConfigureAwait(false);
            if (job.Cts.IsCancellationRequested)
            {
                job.Finish(E2eJobStatus.Canceled, null, E2eCounters.Empty, null, "构建阶段被取消");
                return;
            }
            if (buildExit != 0)
            {
                job.Finish(E2eJobStatus.Failed, buildExit, E2eCounters.Empty, null,
                    "解决方案构建失败（见 build.stdout.log；未产出 TRX 属正常）");
                return;
            }
        }
        await ExecuteTestAsync(job, testArgs).ConfigureAwait(false);
    }

    /// <summary>跑一条 dotnet 命令，输出落 job 目录（构建与测试分文件），返回退出码。</summary>
    private async Task<int> RunProcessAsync(E2eJob job, IReadOnlyList<string> args, string logName)
    {
        var psi = BuildPsi(job, args);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stdoutPath = Path.Combine(job.JobDir, logName + ".stdout.log");
        var stderrPath = Path.Combine(job.JobDir, logName + ".stderr.log");
        var outTask = PumpAsync(proc.StandardOutput, stdoutPath);
        var errTask = PumpAsync(proc.StandardError, stderrPath);
        try { await proc.WaitForExitAsync(job.Cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { TryKillTree(proc); }
        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        return proc.HasExited ? proc.ExitCode : -1;
    }

    /// <summary>dotnet 进程启动参数（构建与测试共用）。</summary>
    private ProcessStartInfo BuildPsi(E2eJob job, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _options.DotNetPath,
            WorkingDirectory = _options.RepoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // 阶梯③是真 Windows：不需要 Wine 变量。CI 默认 true（与 GitHub Actions 同口径）——
        // 少数用例自带 CI 守卫（全屏让位②③依赖 Shell 的 ABN_FULLSCREENAPP 通知，该通知由
        // 「前台激活」触发，而无头 VM 会话 GetForegroundWindow()==0，永不触发）。不设 CI 时
        // 这些用例「跑但红」，把已知环境边界误报成产品回归；设 CI 让它们按各自声明的语义
        // **显式跳过**（skipped 计数可见，不是静默放过）。attended 桌面可请求体传 ci=false。
        if (job.CiMode) psi.Environment["CI"] = "true";
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        return psi;
    }

    /// <summary>执行 dotnet test，落 stdout/stderr，解析 TRX，写终态。</summary>
    private async Task ExecuteTestAsync(E2eJob job, IReadOnlyList<string> args)
    {
        var psi = BuildPsi(job, args);
        using var proc = new Process { StartInfo = psi };
        proc.Start();

        var stdoutTask = PumpAsync(proc.StandardOutput, job.StdoutPath);
        var stderrTask = PumpAsync(proc.StandardError, job.StderrPath);

        var canceled = false;
        try
        {
            await proc.WaitForExitAsync(job.Cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            TryKillTree(proc);
        }

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);

        var stdout = await ReadAllSafe(job.StdoutPath).ConfigureAwait(false);
        var trx = FindTrx(job.JobDir);
        var (counters, failed) = trx != null
            ? E2eTrxParser.ParseFile(trx)
            : (E2eCounters.Empty, new List<E2eFailedTest>());

        // TRX 缺失（未产出）时用控制台汇总兜底——但**不**因此判绿
        if (trx == null)
        {
            var console = E2eTrxParser.ParseConsoleSummary(stdout);
            if (console is { } c) counters = c;
        }
        job.AddFailedTests(failed);

        int? exitCode = canceled ? null : proc.ExitCode;
        var status = canceled
            ? E2eJobStatus.Canceled
            : (exitCode == 0 && counters.Failed == 0 && failed.Count == 0)
                ? E2eJobStatus.Succeeded
                : E2eJobStatus.Failed;

        var error = status == E2eJobStatus.Failed && trx == null
            ? "dotnet test 非零退出且未产出 TRX（见 stdout.log 尾部）"
            : null;

        job.Finish(status, exitCode, counters, trx, error);
    }

    /// <summary>把输出流逐块写入日志文件（同时回显到服务控制台作实时诊断）。</summary>
    private static async Task PumpAsync(StreamReader reader, string path)
    {
        await using var writer = new StreamWriter(path, append: false, Encoding.UTF8) { AutoFlush = true };
        var buffer = new char[8192];
        int n;
        while ((n = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            await writer.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
            Console.Out.Write(buffer, 0, n);
        }
    }

    private static async Task<string> ReadAllSafe(string path)
    {
        try { return await File.ReadAllTextAsync(path).ConfigureAwait(false); }
        catch { return ""; }
    }

    /// <summary>找作业目录下的 TRX（dotnet 可能加随机后缀，取最新一份）。</summary>
    private static string? FindTrx(string jobDir)
    {
        try
        {
            return Directory.Exists(jobDir)
                ? Directory.GetFiles(jobDir, "*.trx", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
        }
        catch { return null; }
    }

    private static void TryKillTree(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (Exception ex) { Console.Error.WriteLine($"[cancel] kill 进程树失败：{ex.Message}"); }
    }

    /// <summary>
    /// 目标程序集 → (csproj 路径, 圈定过滤片段)。只认两个白名单值，**不接受任意路径**——
    /// 服务能以 dotnet test 身份执行任意项目，放开路径等于放开执行面。
    ///
    /// <para>两个目标各自的圈定片段不同，这不是实现细节而是语义：集成程序集整本都是集成用例
    /// （<c>Category=Integration</c>），而 <c>SideDesk.Tests</c> 里绝大多数是纯单测，E2E 只是
    /// 按命名约定的少数真进程用例（<c>FullyQualifiedName~E2ETests</c>，如 ModuleApiBusE2ETests /
    /// DeskPetPluginE2ETests / TavernAiPluginE2ETests）——不圈定就会把近两千条单测一起拉进来。</para>
    /// </summary>
    private (string Project, string Filter) ResolveTarget(string? target) =>
        (target?.Trim().ToLowerInvariant()) switch
        {
            null or "" or "integration" =>
                (Path.Combine(_options.RepoRoot, "tests", "SideDesk.IntegrationTests", "SideDesk.IntegrationTests.csproj"),
                 "Category=Integration"),
            "e2e-named" or "tests" =>
                (Path.Combine(_options.RepoRoot, "tests", "SideDesk.Tests", "SideDesk.Tests.csproj"),
                 "FullyQualifiedName~E2ETests"),
            _ => throw new ArgumentException($"未知 target：{target}（可选 integration / e2e-named）"),
        };

    /// <summary>档位 → 附加过滤片段。<c>All</c> = 不加档位约束（由 target 的圈定片段兜住）。</summary>
    private static string NormalizeSuite(string? suite) => suite?.Trim().ToLowerInvariant() switch
    {
        null or "" or "all" => "All",
        "service" => "Service",
        "desktop" => "Desktop",
        "requireswindows" or "requires-windows" => "RequiresWindows",
        _ => throw new ArgumentException($"未知 suite：{suite}（可选 All/Service/Desktop/RequiresWindows）"),
    };

    /// <summary>档位与调用方追加过滤 → 片段列表（与 target 圈定片段以 <c>&amp;</c> 连接）。</summary>
    private static List<string> BuildFilterParts(string suite, string? extra)
    {
        var parts = new List<string>();
        switch (suite)
        {
            case "Service": parts.Add("Resource=Service"); break;
            case "Desktop": parts.Add("Resource=Desktop"); break;
            case "RequiresWindows": parts.Add("Category=RequiresWindows"); break;
        }
        if (!string.IsNullOrWhiteSpace(extra)) parts.Add(extra!);
        return parts;
    }

    private static string QuoteIfNeeded(string s) => s.Contains(' ') || s.Contains('"') ? $"\"{s}\"" : s;
}
