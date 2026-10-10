using SideDesk.Framework;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace SideDesk
{
    /// <summary>
    /// AI推荐浮动窗：独立无边框透明顶层小窗，固定宽度、高度自适应，不被侧边栏宽度挤压；
    /// 带阴影悬浮在侧边栏边缘（左停靠贴侧栏左缘向右延伸、右停靠贴侧栏右缘向左延伸），
    /// 与主窗口内容明显区隔。内容渲染复用 FloatingContextPanel；
    /// 垂直拖拽 / 双击精简 / 关闭等手势在本窗内处理，垂直位置以 0~1 相对偏移持久化。
    /// </summary>
    public sealed class FloatingContextWindow : Window
    {
        /// <summary>浮窗固定宽度（DIP）：不随侧边栏宽度变化，保证长文本可读</summary>
        public const double FixedWidth = 180;

        /// <summary>浮窗与侧边栏边缘的水平留白（DIP）</summary>
        private const double EdgeMargin = 4;

        private readonly Controls.FloatingContextPanel _panel = new();
        private bool _dragging;
        private double _dragStartScreenY;
        private double _dragStartTop;
        /// <summary>当前垂直相对偏移（0~1，相对属主窗口可放范围）</summary>
        private double _offset;

        /// <summary>关闭按钮点击（仅隐藏，下次触发仍会重新出现）</summary>
        public event Action? CloseRequested;

        /// <summary>点击"问AI"（携带当前内容文本）</summary>
        public event Action<string>? AskAiRequested;

        /// <summary>用户交互（按下拖拽/双击）：宿主据此取消失焦自动隐藏</summary>
        public event Action? UserInteracted;

        /// <summary>窗口显示期间，用户在窗口外部点击了一次鼠标：宿主据此隐藏浮窗并等待下一次出现</summary>
        public event Action? OutsideClick;

        /// <summary>点击"整理文字"（携带当前内容文本）。仅语音来源内容显示该按钮（ADR-0014）</summary>
        public event Action<string>? PolishRequested;

        public FloatingContextWindow(Window owner)
        {
            Owner = owner;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false; // 弹出时不抢占焦点（触发场景多在外部应用输入框内）
            Topmost = true; // 完全居顶：避免被其他应用窗口压住（用户反馈实测被遮挡）
            Width = FixedWidth;
            SizeToContent = SizeToContent.Height;
            Content = _panel;

            _panel.SetCompact(Framework.AppSettings.Instance.FloatingContextCompact);
            _panel.CloseRequested += () => CloseRequested?.Invoke();
            _panel.AskAiRequested += t => AskAiRequested?.Invoke(t);
            _panel.PolishRequested += t => PolishRequested?.Invoke(t);
            _panel.MouseLeftButtonDown += Panel_MouseDown;
            _panel.MouseMove += Panel_MouseMove;
            _panel.MouseLeftButtonUp += Panel_MouseUp;
            _panel.MouseDoubleClick += Panel_DoubleClick;
            // 属主（侧边栏）移动/缩放时跟随重放，保持相对偏移
            owner.LocationChanged += (_, _) => FollowOwner();
            owner.SizeChanged += (_, _) => FollowOwner();
            // 高度变化（换内容/精简切换）后垂直钳制，避免越出侧边栏下缘
            SizeChanged += (_, _) => ClampVertical();
            // 显示期间安装全局鼠标钩子：外部点击一次即隐藏；隐藏/关闭时卸载
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) InstallOutsideClickHook();
                else UninstallOutsideClickHook();
            };
            Closed += (_, _) => UninstallOutsideClickHook();
        }

        // ═══════ 全局鼠标钩子：显示期间外部点击一次即隐藏 ═══════

        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public int x;
            public int y;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private IntPtr _outsideClickHookId = IntPtr.Zero;
        /// <summary>钩子委托需持有引用防止被 GC 回收（回调期间委托失效会崩溃）</summary>
        private NativeMethods.LowLevelKeyboardProc? _outsideClickProc;

        /// <summary>安装全局鼠标按下钩子（幂等）</summary>
        private void InstallOutsideClickHook()
        {
            if (_outsideClickHookId != IntPtr.Zero) return;
            _outsideClickProc = OutsideClickHookCallback;
            using ProcessModule module = Process.GetCurrentProcess().MainModule!;
            _outsideClickHookId = NativeMethods.SetWindowsHookEx(
                WH_MOUSE_LL, _outsideClickProc,
                NativeMethods.GetModuleHandle(module.ModuleName), 0);
        }

        /// <summary>卸载全局鼠标按下钩子（幂等）</summary>
        private void UninstallOutsideClickHook()
        {
            if (_outsideClickHookId == IntPtr.Zero) return;
            NativeMethods.UnhookWindowsHookEx(_outsideClickHookId);
            _outsideClickHookId = IntPtr.Zero;
            _outsideClickProc = null;
        }

        private IntPtr OutsideClickHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                {
                    var hook = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if (!IsPointInsideWindow(hook.x, hook.y))
                        UiDispatch.Post(new Action(() => OutsideClick?.Invoke()));
                }
            }
            return NativeMethods.CallNextHookEx(_outsideClickHookId, nCode, wParam, lParam);
        }

        /// <summary>判断屏幕物理坐标点是否落在本浮窗矩形内（与钩子坐标同为物理像素，无 DPI 换算问题）</summary>
        private bool IsPointInsideWindow(int x, int y)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return false;
            if (!NativeMethods.GetWindowRect(hwnd, out var r)) return false;
            return x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
        }

        /// <summary>浮窗当前是否显示</summary>
        public bool IsPanelVisible => IsVisible;

        /// <summary>显示内容并摆放到侧边栏边缘（垂直按持久化相对偏移恢复）</summary>
        public void ShowContent(string title, string content)
        {
            _panel.Show(title, content);
            _offset = Math.Clamp(Framework.AppSettings.Instance.FloatingContextOffset, 0, 1);
            if (!IsVisible) Show();
            RegisterVisible();   // #471：气泡弹出时据此横向让位
            UpdateLayout(); // 确保 ActualHeight 已测量，位置换算才准确
            Place();
        }

        /// <summary>隐藏浮窗（等同关闭按钮语义，下次触发仍会重新出现）</summary>
        public void HidePanel()
        {
            if (IsVisible) Hide();
            UnregisterVisible();
        }

        // ═══════ 可见登记（#471 避让用）：同栏气泡弹出时读取本窗位置横向让位 ═══════

        private static readonly System.Collections.Generic.Dictionary<Window, FloatingContextWindow> _visibleByOwner = new();

        /// <summary>某侧栏当前可见的推荐浮窗（无则 null）。</summary>
        internal static FloatingContextWindow? VisibleOf(Window owner)
        {
            lock (_visibleByOwner) return _visibleByOwner.TryGetValue(owner, out var w) ? w : null;
        }

        private void RegisterVisible()
        {
            if (Owner is { } o) lock (_visibleByOwner) _visibleByOwner[o] = this;
        }

        private void UnregisterVisible()
        {
            if (Owner is { } o) lock (_visibleByOwner) _visibleByOwner.Remove(o);
        }

        protected override void OnClosed(EventArgs e)
        {
            UnregisterVisible();
            base.OnClosed(e);
        }

        // ═══════ 「整理文字」转发（ADR-0014）：内容渲染复用内部 _panel，宿主只面向本窗调用 ═══════

        /// <summary>当前显示的内容文本</summary>
        public string CurrentContent => _panel.CurrentContent;

        /// <summary>显示/隐藏「整理文字」按钮（仅语音来源内容显示）</summary>
        public void SetPolishAvailable(bool available) => _panel.SetPolishAvailable(available);

        /// <summary>整理进行中：按钮置灰防重复点击</summary>
        public void SetPolishBusy(bool busy) => _panel.SetPolishBusy(busy);

        /// <summary>就地替换内容（整理完成后回填）</summary>
        public void SetContent(string content) => _panel.SetContent(content);

        /// <summary>摆放到侧边栏边缘：贴屏幕外缘、叠在侧栏条上向内延伸；宽度固定不受侧栏宽影响
        /// （几何收敛 FlyoutAnchor.OverlayLeft，#471——贴外缘是悬停展开的不动侧，不随视觉宽度漂移）</summary>
        private void Place()
        {
            if (Owner is not AppBarWindow bar) return;
            Left = FlyoutAnchor.OverlayLeft(bar.DockSide, bar.Left, bar.Width, Width, EdgeMargin);
            double maxTop = Math.Max(0, bar.Height - ActualHeight);
            Top = bar.Top + _offset * maxTop;
        }

        /// <summary>属主移动/缩放后按当前相对偏移重放（未显示时跳过）</summary>
        private void FollowOwner()
        {
            if (IsVisible) Place();
        }

        /// <summary>高度变化后保持 Top 并钳制到属主窗口垂直范围内，同步相对偏移</summary>
        private void ClampVertical()
        {
            if (!IsVisible || Owner is not AppBarWindow bar) return;
            double maxTop = Math.Max(0, bar.Height - ActualHeight);
            Top = Math.Clamp(Top, bar.Top, bar.Top + maxTop);
            SyncOffsetFromTop();
        }

        /// <summary>由当前 Top 反算相对偏移（拖拽/钳制后调用）</summary>
        private void SyncOffsetFromTop()
        {
            if (Owner is not AppBarWindow bar) return;
            double maxTop = Math.Max(1, bar.Height - ActualHeight);
            _offset = Math.Clamp((Top - bar.Top) / maxTop, 0, 1);
        }

        // ═══════ 手势：垂直拖拽 / 双击精简 ═══════

        private void Panel_MouseDown(object sender, MouseButtonEventArgs e)
        {
            UserInteracted?.Invoke();
            if (e.ClickCount > 1) return; // 第二击交给双击处理
            if (e.OriginalSource is System.Windows.Controls.Button) return; // 点击关闭按钮等交互控件时不启动拖拽
            _dragging = true;
            _dragStartScreenY = PointToScreen(e.GetPosition(this)).Y;
            _dragStartTop = Top;
            _panel.CaptureMouse();
        }

        private void Panel_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
            if (Owner is not AppBarWindow bar) return;
            // 用屏幕坐标增量移动窗口（窗口自身坐标会随 Top 变化而自抵消）
            double dy = PointToScreen(e.GetPosition(this)).Y - _dragStartScreenY;
            double maxTop = Math.Max(0, bar.Height - ActualHeight);
            Top = Math.Clamp(_dragStartTop + dy, bar.Top, bar.Top + maxTop);
        }

        private void Panel_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            _panel.ReleaseMouseCapture();

            // 持久化相对位置（0~1）
            SyncOffsetFromTop();
            Framework.AppSettings.Instance.FloatingContextOffset = _offset;
            Framework.AppSettings.Instance.Save();
        }

        private void Panel_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            UserInteracted?.Invoke();
            if (e.OriginalSource is System.Windows.Controls.Button) return; // 双击关闭按钮不切换模式
            bool compact = !_panel.IsCompact;
            _panel.SetCompact(compact);
            Framework.AppSettings.Instance.FloatingContextCompact = compact;
            Framework.AppSettings.Instance.Save();
            e.Handled = true;
        }
    }
}
