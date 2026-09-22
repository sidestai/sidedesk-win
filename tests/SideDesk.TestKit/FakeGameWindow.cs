using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace SideDesk.TestKit
{
    /// <summary>
    /// 模拟全屏游戏窗口：borderless 覆盖主显示器整个 monitor 区域 + WS_EX_TOPMOST
    /// （等价于无边框窗口化游戏的前台形态）。触发 Shell 的 ABN_FULLSCREENAPP 通知路径，
    /// CI 无需真实游戏即可复现「游戏全屏 ↔ AppBar 让位」交互（issue #35）。
    /// Dispose 销毁窗口 = 游戏退出全屏。
    /// </summary>
    /// <remarks>
    /// **窗口由专用 STA 线程拥有并持续泵消息**（本类修复的关键）：
    /// 此前窗口建在调用方（xUnit 线程池）线程上，而该线程不泵消息 —— 测试一旦在 await 上
    /// 等待超过 5 秒，Windows 就判该窗口「无响应」(AppHangB1)，WER 会直接终止整个测试宿主
    /// （表现为「测试主机进程崩溃」，且不产出任何断言信息，极难归因）。
    /// 窗口存活期与其拥有者线程绑定，故必须：专用线程建窗 + GetMessage 循环 + Dispose 时
    /// PostThreadMessage(WM_QUIT) 收尾。
    /// </remarks>
    public sealed class FakeGameWindow : IDisposable
    {
        private IntPtr _hwnd;
        private static ushort _classAtom;
        private Thread? _pumpThread;
        private uint _pumpThreadId;

        /// <summary>窗口句柄（由泵线程创建，构造返回后即可安全读取）</summary>
        public IntPtr Hwnd => _hwnd;

        public FakeGameWindow()
        {
            using var ready = new ManualResetEventSlim(false);
            Exception? failure = null;

            _pumpThread = new Thread(() =>
            {
                try
                {
                    _pumpThreadId = GetCurrentThreadId();

                    // 注册一次性窗口类（静态字段保证同进程多实例复用）
                    if (_classAtom == 0)
                    {
                        _wndProc = User32DefWindowProc;               // 静态引用防 GC 回收
                        var wc = new WNDCLASS
                        {
                            lpszClassName = "SideDeskTestKit_FakeGame",
                            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                        };
                        _classAtom = RegisterClass(ref wc);
                    }

                    // 主显示器完整区域（monitor rect 含任务栏，等价游戏独占屏幕）
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    GetMonitorInfo(MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY), ref mi);

                    _hwnd = CreateWindowEx(
                        WS_EX_TOPMOST | WS_EX_TOOLWINDOW,   // 置顶 + 不进任务栏（更像游戏）
                        _classAtom, "FakeGameWindow",
                        WS_POPUP | WS_VISIBLE,
                        mi.rcMonitor.Left, mi.rcMonitor.Top,
                        mi.rcMonitor.Right - mi.rcMonitor.Left,
                        mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                        IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (_hwnd == IntPtr.Zero)
                        throw new InvalidOperationException("CreateWindowEx failed for fake game window");

                    SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);

                    // 非交互会话(GitHub runner)上 WS_VISIBLE 样式可能不足以让窗口真正进入可见窗口列表
                    // (实测 CI:窗口创建成功但 IsWindowVisible=false,全局 Z 序不可见)——显式 ShowWindow 兜底
                    if (!IsWindowVisible(_hwnd)) ShowWindow(_hwnd, SW_SHOW);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    ready.Set();
                }

                if (failure != null) return;

                // 持续消息循环：窗口存活期间始终保持响应（收到 WM_QUIT 即退出）
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            })
            {
                IsBackground = true,
                Name = "FakeGameWindowPump",
            };
            _pumpThread.SetApartmentState(ApartmentState.STA);
            _pumpThread.Start();
            ready.Wait();
            if (failure != null)
                throw new InvalidOperationException("FakeGameWindow 创建失败：" + failure.Message, failure);
        }

        /// <summary>窗口当前是否系统可见（诊断用；测试断言前可自查）</summary>
        public bool IsVisible => IsWindowVisible(_hwnd);

        /// <summary>销毁窗口 = 游戏退出全屏；同时结束泵线程</summary>
        public void Dispose()
        {
            if (_hwnd != IntPtr.Zero && _pumpThreadId != 0)
            {
                // WM_QUIT 让泵线程退出 GetMessage 循环；窗口随线程退出/进程结束释放
                PostThreadMessage(_pumpThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            _pumpThread?.Join(TimeSpan.FromSeconds(5));
            _hwnd = IntPtr.Zero;
        }

        #region P/Invoke

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO
        {
            public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags;
        }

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
        private static WndProc? _wndProc; // 静态引用防 GC 回收（函数指针不保活委托）

        private static IntPtr User32DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
            => DefWindowProcW(hwnd, msg, wParam, lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam;
            public uint time; public POINT pt;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(
            int exStyle, ushort clsAtom, string text, int style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hmon, ref MONITORINFO mi);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;
        private const int SW_SHOW = 5;
        private const uint MONITOR_DEFAULTTOPRIMARY = 1;
        private const uint WM_QUIT = 0x0012;

        #endregion
    }
}
