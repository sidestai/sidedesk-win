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
    }
}
