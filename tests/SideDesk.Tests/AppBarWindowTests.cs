using System;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// AppBarWindow 常驻置顶守卫纯逻辑（#52）：Win+D 显示桌面热键会把非任务栏窗口
    /// 从置顶层摘除（HWND_NOTOPMOST / HWND_BOTTOM）且不再恢复，守卫据 IsTopmostRemoval
    /// 决定是否追加 SWP_NOZORDER 拦截。窗口级行为已实机验证，这里锁定判定边界。
    /// </summary>
    public class AppBarWindowTests
    {
        private static WINDOWPOS Pos(IntPtr insertAfter, uint flags = 0)
            => new WINDOWPOS { hWndInsertAfter = insertAfter, flags = flags };

        [Fact]
        public void IsTopmostRemoval_NotopmostInsert_IsRemoval()
            => Assert.True(AppBarWindow.IsTopmostRemoval(Pos(HwndConstants.HWND_NOTOPMOST)));

        [Fact]
        public void IsTopmostRemoval_BottomInsert_IsRemoval()
            => Assert.True(AppBarWindow.IsTopmostRemoval(Pos(HwndConstants.HWND_BOTTOM)));

        [Fact]
        public void IsTopmostRemoval_TopInsert_NotRemoval()
            => Assert.False(AppBarWindow.IsTopmostRemoval(Pos(IntPtr.Zero /* HWND_TOP */)));

        [Fact]
        public void IsTopmostRemoval_TopmostInsert_NotRemoval()
            => Assert.False(AppBarWindow.IsTopmostRemoval(Pos(HwndConstants.HWND_TOPMOST)));

        [Fact]
        public void IsTopmostRemoval_NoZOrderFlag_NotRemoval()
            => Assert.False(AppBarWindow.IsTopmostRemoval(
                Pos(HwndConstants.HWND_NOTOPMOST, SetWindowPosFlags.SWP_NOZORDER)));

        [Fact]
        public void IsTopmostRemoval_OtherWindowInsert_NotRemoval()
            => Assert.False(AppBarWindow.IsTopmostRemoval(Pos(new IntPtr(0x1234))));

        // ---------- CoversMonitor（全屏让位判活：触发窗是否仍整屏覆盖显示器） ----------

        private static RECT Rect(int l, int t, int r, int b)
            => new RECT { Left = l, Top = t, Right = r, Bottom = b };

        [Fact]
        public void CoversMonitor_ExactMatch_Covers()
            => Assert.True(AppBarWindow.CoversMonitor(Rect(0, 0, 2560, 1440), Rect(0, 0, 2560, 1440)));

        [Fact]
        public void CoversMonitor_LargerThanMonitor_Covers()
            => Assert.True(AppBarWindow.CoversMonitor(Rect(-10, -10, 2570, 1450), Rect(0, 0, 2560, 1440)));

        [Fact]
        public void CoversMonitor_SlightlyInside_NotCovers()
            => Assert.False(AppBarWindow.CoversMonitor(Rect(0, 0, 2559, 1440), Rect(0, 0, 2560, 1440)));

        [Fact]
        public void CoversMonitor_OffsetWindow_NotCovers()
            => Assert.False(AppBarWindow.CoversMonitor(Rect(100, 100, 2660, 1540), Rect(0, 0, 2560, 1440)));

        [Fact]
        public void CoversMonitor_MinimizedEmptyRect_NotCovers()
            => Assert.False(AppBarWindow.CoversMonitor(Rect(-32000, -32000, -31840, -31972), Rect(0, 0, 2560, 1440)));

        // ---------- SameRect（重定位跳过重复 SETPOS 注册的判定：切断 ABN_POSCHANGED 自激循环） ----------

        [Fact]
        public void SameRect_NoLastRegistration_NotSame()
            => Assert.False(AppBarWindow.SameRect(null, Rect(0, 0, 105, 1400)));

        [Fact]
        public void SameRect_IdenticalRect_Same()
            => Assert.True(AppBarWindow.SameRect(Rect(0, 0, 105, 1400), Rect(0, 0, 105, 1400)));

        [Fact]
        public void SameRect_StaleFullHeightBand_NotSame()
            // 接电视实测场景：陈旧工作区注册的全高 band（B=1440）与落定后矩形（B=1400）不一致，
            // 必须重注册自愈，否则侧栏盖住任务栏
            => Assert.False(AppBarWindow.SameRect(Rect(0, 0, 105, 1440), Rect(0, 0, 105, 1400)));

        [Fact]
        public void SameRect_OtherMonitorBand_NotSame()
            => Assert.False(AppBarWindow.SameRect(Rect(0, 0, 105, 1400), Rect(3440, 0, 3545, 1400)));

        // ---------- 零宽贴边浮动（#908：不注册 AppBar，靠光标边缘判定展开） ----------

        [Fact]
        public void 零宽触发_仅左右边缘两像素内且避开任务栏()
        {
            var monitor = Rect(0, 0, 1920, 1080);
            var work = Rect(0, 0, 1920, 1040);

            Assert.True(AppBarDockMode.IsAtEdge(DockEdge.Left, monitor, work, new POINT { X = 0, Y = 100 }));
            Assert.True(AppBarDockMode.IsAtEdge(DockEdge.Left, monitor, work, new POINT { X = 1, Y = 100 }));
            Assert.False(AppBarDockMode.IsAtEdge(DockEdge.Left, monitor, work, new POINT { X = 2, Y = 100 }));
            Assert.True(AppBarDockMode.IsAtEdge(DockEdge.Right, monitor, work, new POINT { X = 1919, Y = 100 }));
            Assert.True(AppBarDockMode.IsAtEdge(DockEdge.Right, monitor, work, new POINT { X = 1918, Y = 100 }));
            Assert.False(AppBarDockMode.IsAtEdge(DockEdge.Right, monitor, work, new POINT { X = 1917, Y = 100 }));
            Assert.False(AppBarDockMode.IsAtEdge(DockEdge.Left, monitor, work, new POINT { X = 0, Y = 1040 }));
        }

        [Fact]
        public void 零宽触发_副屏负坐标按对应显示器边缘判定()
        {
            var monitor = Rect(-1920, 0, 0, 1080);
            var work = Rect(-1920, 0, 0, 1040);

            Assert.True(AppBarDockMode.IsAtEdge(DockEdge.Left, monitor, work, new POINT { X = -1920, Y = 100 }));
            Assert.True(AppBarDockMode.IsAtEdge(DockEdge.Right, monitor, work, new POINT { X = -1, Y = 100 }));
            Assert.False(AppBarDockMode.IsAtEdge(DockEdge.Left, monitor, work, new POINT { X = 0, Y = 100 }));
        }

        // ---------- 浮窗贴靠基准（#466：悬停展开不得改变浮窗落点） ----------

        [Fact]
        public void 浮窗左缘_收缩态_保持原行为()
        {
            // 左停靠收缩：内缘 = Left + 收缩宽（105）
            Assert.Equal(105, FlyoutAnchor.FlyoutLeft(DockEdge.Left, 0, 105, 105, 420));
            // 右停靠收缩：内缘 = Left（外缘 1080 − 105），浮窗再左移自身宽度
            Assert.Equal(555, FlyoutAnchor.FlyoutLeft(DockEdge.Right, 975, 105, 105, 420));
        }

        [Fact]
        public void 浮窗左缘_悬停展开_不随视觉宽度漂移()
        {
            // 左停靠展开：Left 不变、Width 200 → 内缘仍是 105（按实时 Width 算会给出 200）
            Assert.Equal(105, FlyoutAnchor.FlyoutLeft(DockEdge.Left, 0, 200, 105, 420));
            // 右停靠展开：外缘固定 1080、向内延伸 → Left=880、Width=200；内缘 = 1080 − 105 = 975
            Assert.Equal(555, FlyoutAnchor.FlyoutLeft(DockEdge.Right, 880, 200, 105, 420));
        }

        [Fact]
        public void 收缩内缘_右停靠以外缘为不动侧()
            => Assert.Equal(975, FlyoutAnchor.CollapsedInnerEdge(DockEdge.Right, 880, 200, 105));

        [Fact]
        public void 收缩内缘_左停靠以Left为不动侧()
            => Assert.Equal(105, FlyoutAnchor.CollapsedInnerEdge(DockEdge.Left, 0, 200, 105));
    }
}
