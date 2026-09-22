using SideDesk;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>全屏让位决策纯函数穷举（issue #35）：通知路径与启动自查路径共用此策略</summary>
    public class AppBarFullscreenPolicyTests
    {
        [Theory]
        // 进入 + 同屏 → 让位（无论此前状态——让位幂等）
        [InlineData(true, true, false, (int)AppBarFullscreenAction.Yield)]
        [InlineData(true, true, true, (int)AppBarFullscreenAction.Yield)]
        // 进入 + 异屏 → 不动（副屏全屏视频不压主屏侧栏）
        [InlineData(true, false, false, (int)AppBarFullscreenAction.None)]
        [InlineData(true, false, true, (int)AppBarFullscreenAction.None)]    // 已让位时收到异屏进入：维持现状（本屏无新全屏）
        // 退出 + 曾让位 → 恢复
        [InlineData(false, false, true, (int)AppBarFullscreenAction.Restore)]
        // 退出 + 从未让位 → 不动（避免虚假恢复干扰 Z 序）
        [InlineData(false, false, false, (int)AppBarFullscreenAction.None)]
        [InlineData(false, true, false, (int)AppBarFullscreenAction.None)]
        public void Decide_CoversAllCombinations(bool entering, bool sameMonitor, bool hasYielded, int expected)
            => Assert.Equal((AppBarFullscreenAction)expected, AppBarFullscreenPolicy.Decide(entering, sameMonitor, hasYielded));

        [Fact]
        public void Decide_YieldThenRestore_LifecycleConsistent()
        {
            // 完整生命周期：无游戏(不动) → 游戏进入同屏(让位) → 重复进入(保持) → 退出(恢复) → 再退出(不动)
            Assert.Equal(AppBarFullscreenAction.None, AppBarFullscreenPolicy.Decide(false, false, false));
            Assert.Equal(AppBarFullscreenAction.Yield, AppBarFullscreenPolicy.Decide(true, true, false));
            Assert.Equal(AppBarFullscreenAction.Yield, AppBarFullscreenPolicy.Decide(true, true, true));
            Assert.Equal(AppBarFullscreenAction.Restore, AppBarFullscreenPolicy.Decide(false, false, true));
            Assert.Equal(AppBarFullscreenAction.None, AppBarFullscreenPolicy.Decide(false, false, false));
        }
    }
}
