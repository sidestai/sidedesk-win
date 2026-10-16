using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SideDesk.TestKit;

/// <summary>
/// 真进程 E2E 统一会话：组合 ProcessHost（拉起宿主）+ LogTail（日志等待通道）+ FailureCapture（失败取证），
/// 替代各用例手搓「起进程→等 HTTP→读日志→清理」的样板组合。
///
/// 标准用法（失败自动取证模式）：
/// <code>
/// await using var s = await E2eSession.StartAsync(nameof(我的用例));
/// try
/// {
///     await s.Logs.WaitForEntry("startup", "boot done", timeoutMs: 30000);
///     // …驱动与断言…
/// }
/// catch (Exception ex) { s.Capture(ex.Message); throw; }
/// </code>
/// </summary>
public sealed class E2eSession : IAsyncDisposable
{
    public string TestName { get; }
    public ProcessHost Host { get; }
    public LogTail Logs { get; }

    private E2eSession(string testName, ProcessHost host)
    {
        TestName = testName;
        Host = host;
        Logs = new LogTail(Path.Combine(host.LogsDir, "app.log"));
    }

    /// <summary>拉起真 SideDesk.exe（--test-mode）并等到内置 HTTP 就绪；参数透传 ProcessHost.StartAsync</summary>
    public static async Task<E2eSession> StartAsync(string testName, string? exePath = null,
        int timeoutMs = 30000, int testTimeoutSec = 120, bool withBars = false)
    {
        var host = await ProcessHost.StartAsync(exePath, timeoutMs, testTimeoutSec, withBars);
        return new E2eSession(testName, host);
    }

    /// <summary>进程对象（供 WindowProbe 等探针取 pid）</summary>
    public System.Diagnostics.Process? Process => Host.Process;

    /// <summary>内置 HTTP 客户端（本会话动态端口，#707）</summary>
    public HttpClient Http => Host.Http;

    /// <summary>本会话 WebSocket 端口（动态分配；驱动 WS 桥用它，别再硬编码 19191，#707）</summary>
    public int WsPort => Host.WsPort;

    // ── 迁移面：ProcessHost 上既有能力的直通，让调用点不必退回 host ──────────
    /// <summary>本会话数据目录（#707 起为每会话 GUID 目录，不再是固定 %TEMP%\SideDesk-test）</summary>
    public string AppDataDir => Host.AppDataDir;

    /// <summary>日志目录</summary>
    public string LogsDir => Host.LogsDir;

    /// <summary>等待进程自然退出（--test-timeout 到点 Shutdown），返回退出码</summary>
    public Task<int> WaitForExitAsync(int timeoutMs = 30000) => Host.WaitForExitAsync(timeoutMs);

    /// <summary>进程是否已退出</summary>
    public bool ExitedCleanly => Host.ExitedCleanly;

    /// <summary>整读 app.log 全部行（要「等日志」请用 <see cref="Logs"/>，别再整读轮询）</summary>
    public string[] ReadAppLog() => Host.ReadAppLog();

    /// <summary>整读 crash.log（无则空数组）</summary>
    public string[] ReadCrashLog() => Host.ReadCrashLog();

    /// <summary>采集失败取证包，返回落盘目录（%TEMP%\sidedesk-testkit\artifacts-…，见 FailureCapture）</summary>
    public string Capture(string? reason = null) => FailureCapture.Capture(TestName, Host, reason);

    public ValueTask DisposeAsync()
    {
        Host.Dispose();
        return ValueTask.CompletedTask;
    }
}
