using System;
using System.Threading.Tasks;

namespace SideDesk.TestKit;

/// <summary>
/// E2E 场景入口：一行拉起真 SideDesk.exe、跑场景体、失败自动取证、用完清理。
/// 把各用例手搓的「起进程 → 等就绪 → 断言 → Dispose」样板压成一次调用，
/// 并且**失败取证不再依赖用例自觉写 try/catch**。
///
/// 标准形态：
/// <code>
/// [Fact]
/// public Task 起动后有启动里程碑() => E2e.Run(nameof(起动后有启动里程碑), async s =>
/// {
///     await s.Logs.WaitForEntry("startup", "boot done", timeoutMs: 30000);
///     // …HTTP / WindowProbe / 断言…
/// });
/// </code>
/// 需要整生命周期（跨用例共用一个进程、或等进程自退出）的场景，
/// 直接用 <see cref="E2eSession"/> 自行管理——本入口只管「一个用例一个进程」这一种形态。
/// </summary>
public static class E2e
{
    /// <summary>
    /// 跑一个「一个用例一个进程」的 E2E 场景。body 抛出任何异常时先采失败取证
    /// （app.log 尾部 + crash.log + 窗口 Z 序快照落盘），再原样抛出——用例结论不变，只是红了有据可查。
    /// </summary>
    public static async Task Run(string testName, Func<E2eSession, Task> body,
        string? exePath = null, int timeoutMs = 30000, int testTimeoutSec = 120, bool withBars = false)
    {
        await using var s = await E2eSession.StartAsync(testName, exePath, timeoutMs, testTimeoutSec, withBars);
        try
        {
            await body(s);
        }
        catch (Exception ex)
        {
            // 取证失败绝不盖掉用例本体异常（FailureCapture 内部已逐步兜底，这里再兜一层）
            try { s.Capture(ex.Message); }
            catch { /* 静默: 取证本身失败时仍须把原始断言异常抛回去 */ }
            throw;
        }
    }

    /// <summary>同步体的重载（体里不需要 await 的场景）</summary>
    public static Task Run(string testName, Action<E2eSession> body,
        string? exePath = null, int timeoutMs = 30000, int testTimeoutSec = 120, bool withBars = false)
        => Run(testName, s => { body(s); return Task.CompletedTask; }, exePath, timeoutMs, testTimeoutSec, withBars);
}
