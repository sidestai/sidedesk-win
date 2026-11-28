using System.Diagnostics;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 进程回收器单测（#54）：验证 kill-on-close 作业确实装配到位、进程确实入作业。
/// 不直接验证"宿主死亡触发回收"——那需要杀死 testhost 自身，由内核语义保证，
/// 此处验证的是我们这侧的两个前提条件（标志位 + 挂载成功）。
/// </summary>
public class ProcessReaperTests
{
    [Fact]
    // Linux/Wine 上跑不了：这条断言的是 Job Object 的 kill-on-close 标志位
    // （ProcessReaper.IsKillOnCloseEnabled），Wine 不保留它。
    // 取证：连跑 3 轮稳定 `Expected: True / Actual: False`，不是抖动。
    // 同类的「Attach 后进程进入回收作业」只查挂载成功（Attach 是通的，实测能过），
    // 故按 trait 精确排除而不是整类排除。
    [Trait("Category", "RequiresWindows")]
    public void 作业已设KillOnClose标志()
    {
        // 触碰任意观测属性即完成惰性创建，再查询标志
        Assert.True(ProcessReaper.IsKillOnCloseEnabled);
    }

    [Fact]
    public void Attach后进程进入回收作业()
    {
        // ping 常驻约 60s：给查询留足窗口；testhost 退出时由作业统一回收
        using var proc = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1") { UseShellExecute = false })!;
        try
        {
            ProcessReaper.Attach(proc);
            Assert.Contains(proc.Id, ProcessReaper.GetAssignedProcessIds());
        }
        finally
        {
            try { proc.Kill(); } catch { /* 已退出则忽略 */ }
        }
    }
}
