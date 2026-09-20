using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SideDesk.TestKit
{
    /// <summary>Win32 RECT（屏幕坐标）</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>窗口 Z 序/层级快照中单个窗口的信息</summary>
    public sealed class WindowInfo
    {
        public IntPtr Hwnd { get; init; }
        public uint Pid { get; init; }
        public string Title { get; init; } = "";
        public string ClassName { get; init; } = "";
        public bool IsVisible { get; init; }
        public bool IsTopmost { get; init; }
        public RECT Rect { get; init; }
        public int ZIndex { get; init; } // 0 = Z 序最顶（EnumWindows 顺序）

        public override string ToString()
            => $"[Z{ZIndex}] hwnd={Hwnd} topmost={IsTopmost} visible={IsVisible} rect=({Rect.Left},{Rect.Top},{Rect.Right},{Rect.Bottom}) class='{ClassName}' title='{Title}'";
    }

    /// <summary>
    /// 窗口层级探针：按进程枚举可见顶级窗口（EnumWindows 自顶向下即 Z 序），
    /// 提供 topmost 断言与 Z 序诊断快照（取证输出）。纯 P/Invoke，无 WPF/WinForms 依赖。
    /// </summary>
    public static class WindowProbe
    {
        /// <summary>枚举目标进程的全部可见顶级窗口（按 Z 序从顶到底）</summary>
        public static List<WindowInfo> Snapshot(int pid) => SnapshotCore(pid, visibleOnly: true);

        /// <summary>诊断快照：进程全部窗口（含不可见）的可读 dump——E2E 失败时打印即取证（issue #35 L2 能力）</summary>
        public static string Dump(int pid) =>
            string.Join(Environment.NewLine, SnapshotCore(pid, visibleOnly: false).Select(w => w.ToString()));

        /// <summary>进程是否存在可见的 topmost 窗口（AppBar 常驻置顶 = true；全屏让位置底后 = false）</summary>
        public static bool HasTopmostVisibleWindow(int pid) => Snapshot(pid).Any(w => w.IsTopmost);

        /// <summary>a 是否在 b 之上（Z 序索引小者在上面；任一窗口不可见/不属于快照范围返回 null）</summary>
        public static bool? IsAbove(IntPtr a, IntPtr b, int pid)
        {
            var snap = Snapshot(pid);
            int ia = snap.FindIndex(w => w.Hwnd == a), ib = snap.FindIndex(w => w.Hwnd == b);
            return (ia >= 0 && ib >= 0) ? (bool?)(ia < ib) : null;
        }

        /// <summary>全局 Z 序快照（跨进程，按 Z 序从顶到底）——遮挡语义（谁压谁）必须全局比较，单进程快照只看得见自己</summary>
        public static List<WindowInfo> GlobalSnapshot() => SnapshotCore(0, visibleOnly: true);

        /// <summary>跨进程 Z 序比较：a 是否在 b 之上（窗口不可见返回 null）</summary>
        public static bool? IsAboveHwnd(IntPtr a, IntPtr b)
        {
            var snap = GlobalSnapshot();
            int ia = snap.FindIndex(w => w.Hwnd == a), ib = snap.FindIndex(w => w.Hwnd == b);
            return (ia >= 0 && ib >= 0) ? (bool?)(ia < ib) : null;
        }

        /// <summary>找目标进程的 AppBar 形态窗口：贴显示器边缘的窄条（宽或高 ≤ 260px 且至少一维贴 monitor 边）</summary>
        public static List<WindowInfo> FindEdgeBars(int pid) =>
            Snapshot(pid).Where(w =>
            {
                var wWidth = w.Rect.Right - w.Rect.Left;
                var wHeight = w.Rect.Bottom - w.Rect.Top;
                bool narrow = (wWidth <= 260 && wHeight > wWidth * 2) || (wHeight <= 260 && wWidth > wHeight * 2);
                bool atEdge = w.Rect.Left <= 0 || w.Rect.Top <= 0; // 简化：贴主屏边（多屏副屏 bar 由同屏判定覆盖主场景
                return narrow && atEdge;
            }).ToList();

        /// <summary>
        /// 环境是否已有全屏应用（issue #35 环境守卫）：全局找四边顶满所在显示器、可交互（非 NOACTIVATE/TRANSPARENT）、
        /// 非系统壳层的窗口。判定与产品 AppBarWindow.DetectFullscreenWindowOnMonitor 对齐（测试基建不引用主工程，逻辑镜像并注明）。
        /// </summary>
        public static bool HasFullscreenOverlayApp()
        {
            foreach (var w in GlobalSnapshot())
            {
                int ex = GetWindowLong(w.Hwnd, GWL_EXSTYLE);
                if ((ex & 0x08000000) != 0 || (ex & 0x00000020) != 0) continue;  // NOACTIVATE / TRANSPARENT
                if (w.ClassName is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                    or "Windows.UI.Core.CoreWindow" or "CEF-OSC-WIDGET" or "Xaml_WindowedPopupClass") continue;
                var mon = MonitorFromWindow(w.Hwnd, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(mon, ref mi)) continue;
                const int T = 8;
                if (w.Rect.Left <= mi.rcMonitor.Left + T && w.Rect.Right >= mi.rcMonitor.Right - T &&
                    w.Rect.Top <= mi.rcMonitor.Top + T && w.Rect.Bottom >= mi.rcMonitor.Bottom - T)
                    return true;
            }
            return false;
        }

        #region P/Invoke

        private static List<WindowInfo> SnapshotCore(int pid, bool visibleOnly)
        {
            var result = new List<WindowInfo>();
            int z = 0;
            EnumWindows((hwnd, _) =>
            {
                uint wndPid = 0;
                GetWindowThreadProcessId(hwnd, out wndPid);
                if (pid == 0 || wndPid == (uint)pid)
                {
                    bool visible = IsWindowVisible(hwnd);
                    if (!visibleOnly || visible)
                    {
                        var sb = new StringBuilder(256);
                        GetWindowText(hwnd, sb, 256);
                        var cb = new StringBuilder(256);
                        GetClassName(hwnd, cb, 256);
                        GetWindowRect(hwnd, out var rect);
                        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                        result.Add(new WindowInfo
                        {
                            Hwnd = hwnd,
                            Pid = wndPid,
                            Title = sb.ToString(),
                            ClassName = cb.ToString(),
                            IsVisible = visible,
                            IsTopmost = (exStyle & WS_EX_TOPMOST) != 0,
                            Rect = rect,
                            ZIndex = z,
                        });
                        z++;
                    }
                }
                return true; // 继续枚举
            }, IntPtr.Zero);
            return result;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        #endregion
    }
}
