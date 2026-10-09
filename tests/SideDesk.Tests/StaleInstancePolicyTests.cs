using SideDesk;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 残留实例回收等待策略纯函数穷举（issue #532）：命中渲染恢复握手 PID 用长窗口，
/// 其余场景一律短宽限——避免为等一个非握手实例而拖慢正常启动。
/// </summary>
public class StaleInstancePolicyTests
{
    [Theory]
    [InlineData(100, 100, StaleInstancePolicy.RecoveryHandshakeWaitMs)] // 命中握手对象
    [InlineData(100, 200, StaleInstancePolicy.DefaultGraceWaitMs)]      // 其他实例
    [InlineData(100, 0, StaleInstancePolicy.DefaultGraceWaitMs)]        // 非渲染恢复链拉起
    public void WaitMsFor_按是否握手对象取窗口(int pid, int handshakePid, int expected)
        => Assert.Equal(expected, StaleInstancePolicy.WaitMsFor(pid, handshakePid));

    [Fact]
    public void WaitMsFor_握手窗口长于默认宽限()
        => Assert.True(StaleInstancePolicy.RecoveryHandshakeWaitMs > StaleInstancePolicy.DefaultGraceWaitMs);
}
