using System;
using System.Linq;
using SideDesk;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>Settings 实例方法：显示器/虚拟桌面配置管理（纯内存逻辑）</summary>
    public class SettingsInstanceTests
    {
        // ---------- Settings.GetMonitor ----------

        [Fact]
        public void GetMonitor_AutoExtends()
        {
            var s = new Settings();
            var m = s.GetMonitor(3);
            Assert.True(s.Monitors.Count >= 4);
            Assert.Same(m, s.Monitors[3]);
        }

        [Fact]
        public void GetMonitor_NegativeIndex_ClampsToZero()
        {
            var s = new Settings();
            s.Monitors.Clear();
            var m = s.GetMonitor(-5);
            Assert.Single(s.Monitors);
            Assert.Same(s.Monitors[0], m);
        }

        // ---------- Settings.GetDesktopProfile ----------

        [Fact]
        public void GetDesktopProfile_CreatesIfMissing()
        {
            var s = new Settings();
            s.Monitors.Add(new MonitorDockSettings { LeftPanelWidth = 200 });
            var desktopId = Guid.NewGuid();
            var profile = s.GetDesktopProfile(desktopId, createIfMissing: true);
            Assert.NotNull(profile);
            Assert.Equal(desktopId, profile.DesktopId);
            // 新 profile 从全局 Monitors 复制
            Assert.Equal(200, profile.Monitors[0].LeftPanelWidth);
        }

        [Fact]
        public void GetDesktopProfile_ReturnsExisting()
        {
            var s = new Settings();
            var id = Guid.NewGuid();
            var p1 = s.GetDesktopProfile(id);
            var p2 = s.GetDesktopProfile(id);
            Assert.Same(p1, p2);
        }

        [Fact]
        public void GetDesktopProfile_DontCreate_ReturnsEmptyProfile()
        {
            var s = new Settings();
            var id = Guid.NewGuid();
            var profile = s.GetDesktopProfile(id, createIfMissing: false);
            Assert.NotNull(profile);
            Assert.Equal(id, profile!.DesktopId);  // 返回空 profile（不写入列表）
            Assert.Empty(s.VirtualDesktops);       // 确认未实际创建
        }

        // ---------- Settings.GetCurrentMonitor ----------

        [Fact]
        public void GetCurrentMonitor_NullDesktopId_FallsBackToGlobal()
        {
            var s = new Settings();
            s.Monitors.Add(new MonitorDockSettings { LeftPanelWidth = 300 });
            var m = s.GetCurrentMonitor(0, desktopId: null);
            Assert.Equal(300, m.LeftPanelWidth);
        }

        [Fact]
        public void GetCurrentMonitor_EmptyGuid_FallsBackToGlobal()
        {
            var s = new Settings();
            var m = s.GetCurrentMonitor(0, desktopId: Guid.Empty);
            Assert.Equal(105, m.LeftPanelWidth); // 默认值
        }

        // ---------- Settings.GetMonitorForDesktop ----------

        [Fact]
        public void GetMonitorForDesktop_CreatesAndReturns()
        {
            var s = new Settings();
            var id = Guid.NewGuid();
            var m = s.GetMonitorForDesktop(id, 0);
            Assert.NotNull(m);
            Assert.Equal(105, m.LeftPanelWidth);
        }
    }
}
