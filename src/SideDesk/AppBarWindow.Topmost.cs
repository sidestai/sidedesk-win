// ============================================================================
// AppBarWindow.Topmost.cs — 常驻置顶子系统（自 AppBarWindow.cs 迁出）
// 内容：topmost 摘除拦截 + 周期看门狗自愈 + 全屏让位的触发窗判活。
// 迁出原因：ADR-0011 要求巨类「只减不增」，本子系统自成一域，整块迁出（#52/#35 合并时）。
// ============================================================================
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SideDesk;

public partial class AppBarWindow   // 基类由主声明给出，partial 不重复（门禁按 `: Window` 计数）
{
        /// <summary>
        /// 判断一次 Z 序变更是否为"摘除置顶"方向（Win+D 显示桌面热键对非任务栏窗口的行为，#52）。
        /// 供 WM_WINDOWPOSCHANGING 守卫决定是否追加 SWP_NOZORDER；纯函数便于单测。
        /// </summary>
        internal static bool IsTopmostRemoval(WINDOWPOS pos)
            => (pos.flags & SetWindowPosFlags.SWP_NOZORDER) == 0
               && (pos.hWndInsertAfter == HwndConstants.HWND_NOTOPMOST
                   || pos.hWndInsertAfter == HwndConstants.HWND_BOTTOM);

        /// <summary>
        /// 启动常驻置顶看门狗（250ms 周期）：Win+D 显示桌面摘除 topmost 位不伴随任何窗口消息（实测 #52），
        /// WINDOWPOSCHANGED/ABN_POSCHANGED 等事件触发点可能等不到，由周期自检保证最坏 250ms 内恢复。
        /// 已置顶时 EnsureTopmost 零开销直接返回，常态开销可忽略。
        /// </summary>
        private void StartTopmostWatchdog()
        {
            _topmostWatchdog = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _topmostWatchdog.Tick += (s, e) =>
            {
                var hwnd = _registeredHwnd != IntPtr.Zero ? _registeredHwnd : new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                if (_fullscreenYielded)
                {
                    // 让位状态自检：触发窗已销毁/最小化/不再整屏覆盖本屏（Win+D 最小化游戏、错过 ABN
                    // 退出通知等），连续失效达阈值即恢复置顶——否则侧栏沉在桌面层下永久"隐藏"（#52）
                    if (IsYieldTriggerStillFullscreen(hwnd)) _yieldInvalidTicks = 0;
                    else if (++_yieldInvalidTicks >= YieldRecoverTicks) RestoreTopmostAfterFullscreen(hwnd);
                }
                else
                {
                    EnsureTopmost(hwnd);
                }
            };
            _topmostWatchdog.Start();
        }

        /// <summary>
        /// 本次全屏让位的触发窗口是否仍处于"整屏覆盖本屏"的全屏状态：
        /// 窗口已销毁/最小化/不再覆盖本 AppBar 所在显示器，即视为让位条件失效，应恢复置顶。
        /// 注意不能用"前台是否全屏"判断——无边框全屏游戏挂后台 + 用户在副屏工作是合法让位场景。
        /// </summary>
        private bool IsYieldTriggerStillFullscreen(IntPtr myHwnd)
        {
            var trigger = _yieldTriggerHwnd;
            if (trigger == IntPtr.Zero || trigger == myHwnd) return false;
            if (!NativeMethods.IsWindow(trigger) || NativeMethods.IsIconic(trigger) ||
                !NativeMethods.IsWindowVisible(trigger)) return false;
            var triggerMon = NativeMethods.MonitorFromWindow(trigger, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var myMon = NativeMethods.MonitorFromWindow(myHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (triggerMon == IntPtr.Zero || triggerMon != myMon) return false;
            var info = new MONITORINFO();
            info.cbSize = Marshal.SizeOf<MONITORINFO>();
            if (!NativeMethods.GetMonitorInfo(triggerMon, ref info)) return false;
            if (!NativeMethods.GetWindowRect(trigger, out var rect)) return false;
            return CoversMonitor(rect, info.rcMonitor);
        }

        /// <summary>窗口矩形是否完整覆盖显示器区域（纯函数便于单测）。</summary>
        internal static bool CoversMonitor(RECT window, RECT monitor)
            => window.Left <= monitor.Left && window.Top <= monitor.Top
               && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

        /// <summary>
        /// 确保窗口处于置顶层：topmost 位被外部摘除时恢复（Win+D 显示桌面热键的实测症状即仅摘 topmost，#52）。
        /// 仅在 Topmost=true 且未处于全屏让位时干预；已置顶则不动（重注册/常规路径零日志零开销）。
        /// </summary>
        private void EnsureTopmost(IntPtr hwnd)
        {
            if (!Topmost || _fullscreenYielded) return;
            try
            {
                long exStyle = NativeMethods.GetWindowLongPtr(hwnd, WindowLongIndex.GWL_EXSTYLE);
                if ((exStyle & WindowStyleEx.WS_EX_TOPMOST) != 0) return;

                _allowZOrderChange = true;
                try
                {
                    NativeMethods.SetWindowPos(hwnd, HwndConstants.HWND_TOPMOST, 0, 0, 0, 0,
                        SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE | SetWindowPosFlags.SWP_NOACTIVATE);
                }
                finally { _allowZOrderChange = false; }
                Framework.RuntimeLog.Debug("[AppBar] topmost 被外部摘除（Win+D 显示桌面等），已自愈恢复置顶");
                LogEvent("TopmostReasserted");
            }
            catch (Exception ex)
            {
                // 自愈失败不致命：下次 WM_WINDOWPOSCHANGED 会再试
                Framework.RuntimeLog.Debug($"[AppBar] EnsureTopmost 失败: {ex.Message}");
            }
        }
}