using System;
using System.Runtime.InteropServices;

namespace SideDesk.TestKit
{
    /// <summary>
    /// 模拟全屏游戏窗口：borderless 覆盖主显示器整个 monitor 区域 + WS_EX_TOPMOST
    /// （等价于无边框窗口化游戏的前台形态）。触发 Shell 的 ABN_FULLSCREENAPP 通知路径，
    /// CI 无需真实游戏即可复现「游戏全屏 ↔ AppBar 让位」交互（issue #35）。
    /// Dispose 销毁窗口 = 游戏退出全屏。
    /// </summary>
    public sealed class FakeGameWindow : IDisposable
    {
        public IntPtr Hwnd { get; }
        private static ushort _classAtom;
        private readonly bool _ownedClass;

        public FakeGameWindow()
        {
            // 注册一次性窗口类（静态字段保证同进程多实例复用）
            if (_classAtom == 0)
            {
                _wndProc = User32DefWindowProc;                       // 静态引用防 GC 回收
                var wc = new WNDCLASS
                {
                    lpszClassName = "SideDeskTestKit_FakeGame",
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                };
                _classAtom = RegisterClass(ref wc);
                _ownedClass = true;
            }

            // 主显示器完整区域（monitor rect 含任务栏，等价游戏独占屏幕）
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY), ref mi);

            Hwnd = CreateWindowEx(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW,   // 置顶 + 不进任务栏（更像游戏）
                _classAtom, "FakeGameWindow",
                WS_POPUP | WS_VISIBLE,
                mi.rcMonitor.Left, mi.rcMonitor.Top,
                mi.rcMonitor.Right - mi.rcMonitor.Left,
                mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (Hwnd == IntPtr.Zero)
                throw new InvalidOperationException("CreateWindowEx failed for fake game window");

            SetWindowPos(Hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            PumpOnce();

            // 非交互会话(GitHub runner)上 WS_VISIBLE 样式可能不足以让窗口真正进入可见窗口列表
            // (实测 CI:窗口创建成功但 IsWindowVisible=false,全局 Z 序不可见)——显式 ShowWindow 兜底并输出诊断
            if (!IsWindowVisible(Hwnd))
            {
                ShowWindow(Hwnd, SW_SHOW);
                PumpOnce();
                Console.WriteLine($"[FakeGameWindow] WS_VISIBLE 未生效,已显式 SW_SHOW,现在可见={IsWindowVisible(Hwnd)}");
            }
        }

        /// <summary>窗口当前是否系统可见（诊断用；测试断言前可自查）</summary>
        public bool IsVisible => IsWindowVisible(Hwnd);

        /// <summary>泵一轮消息让窗口真正进入系统窗口管理（Z 序参与判定）。
        /// 必须 DispatchMessage：WM_PAINT 不经窗口过程处理就不会移除，纯 Peek 会死循环。</summary>
        public void PumpOnce(int maxMessages = 200)
        {
            for (int i = 0; i < maxMessages && PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE); i++)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        public void Dispose()
        {
            if (Hwnd != IntPtr.Zero) DestroyWindow(Hwnd);
        }

        #region P/Invoke

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WNDCLASS
        {
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        }

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        private static WndProc? _wndProc; // 静态引用防 GC 回收（函数指针不保活）

        private static IntPtr User32DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
            => DefWindowProcW(hwnd, msg, wParam, lParam);

        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, ushort classAtom, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hmon, ref MONITORINFO info);

        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;
        private const uint PM_REMOVE = 1;
        private const int SW_SHOW = 5;
        private const uint MONITOR_DEFAULTTOPRIMARY = 1;

        #endregion
    }
}
