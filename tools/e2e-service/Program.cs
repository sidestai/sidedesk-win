using System.Text.Json;
using SideDesk.E2eService;

// ─────────────────────────────────────────────────────────────────────────────
// E2E 测试服务（#739）：把集成档封装成**环回 HTTP 服务**，供宿主/CI 远程触发并取回结果。
//
// 端点（全部绑 127.0.0.1，与产品 19191/19192/19195 同口径——本机调试面，不鉴权）：
//   GET  /health          → 服务与仓库就绪状态（dotnet 版本、仓库根、队列长度）
//   POST /run             → 入队并**同步等到终态**，返回作业快照
//   GET  /jobs            → 全部作业（升序）
//   GET  /jobs/{id}       → 单个作业快照
//   POST /jobs/{id}/cancel→ 请求取消（进程树 kill）
//
// 单一职责：只管「跑哪个档 → 解析结果 → 落盘取证」。不含任何产品业务逻辑，
// 不引用 src/SideDesk，不参与宿主构建（见 csproj 注释）。
// ─────────────────────────────────────────────────────────────────────────────

// 自检模式：解析器是全服务的主判据，用内嵌夹具做阳性对照（不需要仓库、不需要网络）。
if (args.Length == 1 && args[0] == "--self-test")
{
    var (selfPassed, selfFailures) = E2eTrxParserSelfTest.Run();
    foreach (var f in selfFailures) Console.Error.WriteLine("  [FAIL] " + f);
    Console.WriteLine(selfFailures.Count == 0
        ? $"E2eTrxParser self-test: {selfPassed}/{selfPassed} passed"
        : $"E2eTrxParser self-test: {selfPassed} passed, {selfFailures.Count} FAILED");
    Environment.Exit(selfFailures.Count == 0 ? 0 : 1);
    return;
}

var options = E2eServiceOptions.Parse(args);
var runner = new E2eJobRunner(options);

var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
// 只绑回环：服务能做到「在 guest 上以 dotnet test 身份执行任意测试过滤」，绝不能暴露到网络面
builder.WebHost.ConfigureKestrel(k => k.ListenLocalhost(options.Port));
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

var app = builder.Build();

app.MapGet("/health", () =>
{
    var dotnetOk = TryDotnet(options.DotNetPath, out var version);
    return Results.Json(new
    {
        service = "sidedesk-e2e",
        status = dotnetOk ? "ready" : "degraded",
        port = options.Port,
        repoRoot = options.RepoRoot,
        workDir = options.WorkDir,
        configuration = options.Configuration,
        dotnet = options.DotNetPath,
        dotnetVersion = version,
    });
});

app.MapPost("/run", async (E2eRunRequest? req, HttpContext ctx) =>
{
    try
    {
        var view = await runner.RunAsync(req ?? new E2eRunRequest(null, null, null, null, null, null), ctx.RequestAborted);
        return Results.Json(view);
    }
    catch (ArgumentException ex)   // 入参非法：客户端错误，不是服务故障
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapGet("/jobs", () => Results.Json(runner.List()));

app.MapGet("/jobs/{id}", (string id) =>
{
    var view = runner.Get(id);
    return view is null ? Results.NotFound(new { error = $"作业不存在：{id}" }) : Results.Json(view);
});

app.MapPost("/jobs/{id}/cancel", (string id) =>
    runner.Cancel(id)
        ? Results.Json(new { canceled = true, id })
        : Results.NotFound(new { error = $"作业不存在：{id}" }));

app.Logger.LogInformation("E2E 测试服务监听 http://127.0.0.1:{Port}（仓库 {Repo}）", options.Port, options.RepoRoot);
app.Run();

// dotnet 可用性探测（/health 的判据；异常一律视为不可用，不让 health 端点自己抛）
static bool TryDotnet(string path, out string version)
{
    version = "unknown";
    try
    {
        var psi = new System.Diagnostics.ProcessStartInfo(path, "--version")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var p = System.Diagnostics.Process.Start(psi);
        if (p is null) return false;
        var output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit(10_000);
        if (p.HasExited && p.ExitCode == 0)
        {
            version = output;
            return true;
        }
        return false;
    }
    catch
    {
        return false;   // 静默: path 不存在/无权限 → 就是「不可用」，不刷日志
    }
}
