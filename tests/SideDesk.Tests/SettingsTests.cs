using System;
using System.Linq;
using SideDesk;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>Settings 纯逻辑：通知免打扰 / 显示器停靠配置（不触磁盘，Save/Load 路径无注入缝隙，暂不测）</summary>
    public class SettingsTests
    {
        // ---------- ShouldShowNotice / DismissNotice ----------

        [Fact]
        public void Notice_NeverDismissed_Shows()
            => Assert.True(new Settings().ShouldShowNotice("welcome"));

        [Fact]
        public void Notice_DismissedForever_NeverShows()
        {
            var s = new Settings();
            s.DismissNotice("welcome");
            Assert.False(s.ShouldShowNotice("welcome"));
            Assert.False(s.ShouldShowNotice("welcome", TimeSpan.FromDays(30)));
        }

        [Fact]
        public void Notice_SuppressPeriodElapsed_ShowsAgain()
        {
            var s = new Settings();
            s.DismissNotice("tip");
            // 负周期 = 视为已过期（避免依赖真实时钟的等价写法）
            Assert.True(s.ShouldShowNotice("tip", TimeSpan.FromMilliseconds(-1)));
        }

        [Fact]
        public void Notice_KeysIndependent()
        {
            var s = new Settings();
            s.DismissNotice("a");
            Assert.True(s.ShouldShowNotice("b"));
        }

        // ---------- MonitorDockSettings / DesktopDockProfile ----------

        [Fact]
        public void GetMonitor_AutoExtendsWithDefaults()
        {
            var profile = new DesktopDockProfile();
            var m = profile.GetMonitor(2); // 列表自动扩展到 index，负索引夹到 0
            Assert.Equal(3, profile.Monitors.Count);
            Assert.Same(m, profile.Monitors[2]);
            Assert.Equal(105, m.LeftPanelWidth);
            Assert.True(m.LeftHoverEnabled);
            Assert.False(m.RightHoverEnabled);
        }

        [Fact]
        public void GetMonitor_NegativeIndex_ClampsToZero()
        {
            var profile = new DesktopDockProfile();
            var m = profile.GetMonitor(-5);
            Assert.Single(profile.Monitors);
            Assert.Same(profile.Monitors[0], m);
        }

        [Fact]
        public void CopyFrom_IsDeepCopy_SourceMutationDoesNotLeak()
        {
            var src = new DesktopDockProfile();
            src.Monitors.Add(new MonitorDockSettings { LeftPanelWidth = 222 });
            var dst = new DesktopDockProfile();
            dst.CopyFrom(src);

            src.Monitors[0].LeftPanelWidth = 999;

            Assert.Equal(222, dst.Monitors[0].LeftPanelWidth);
            Assert.Single(dst.Monitors);
        }
    }
}
