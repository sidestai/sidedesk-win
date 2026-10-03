using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SideDesk
{
    /// <summary>
    /// AppBar 窗口基类，实现窗口停靠到屏幕边缘并保留屏幕空间
    /// </summary>
    public partial class AppBarWindow : Window
    {
        #region Configuration

        /// <summary>
        /// 停靠边缘 (Left / Right)
        /// </summary>
        public DockEdge DockSide { get; set; } = DockEdge.Left;

        /// <summary>
        /// AppBar 宽度（逻辑像素 DIP，恒定不随 DPI 缩放；注册给系统的物理宽度 = DIP * 该屏缩放）
        /// </summary>
        public int AppBarWidth { get; set; } = 400;

        /// <summary>
        /// 目标显示器索引 (0 = 主显示器)
        /// </summary>
        public int ScreenIndex { get; set; } = 0;

        /// <summary>
        /// 鼠标悬停时的展开宽度（逻辑像素 DIP，恒定；物理 = DIP * 该屏缩放）
        /// </summary>
        public int ExpandedWidth { get; set; } = 200;

        #endregion

        #region State

        public bool IsAppBarRegistered { get; private set; } = false;

        private int _callbackMessageId;
        private bool _isMoveLocked = false;
        private bool _isPositioning = false;
        private HwndSource? _hwndSource;
        private IntPtr _registeredHwnd = IntPtr.Zero; // 保存注册时的窗口句柄
        private bool _isHoverExpanded = false;
        private bool _allowZOrderChange = false; // 自身主动发起 Z 序变更（全屏让位）时置 true，PreventMoveHook 据此放行
        private bool _fullscreenYielded = false; // 当前是否因全屏应用而让位（沉底）中——退出通知据此决定是否恢复
        private IntPtr _yieldTriggerHwnd = IntPtr.Zero; // 触发本次让位的前台窗口——看门狗据此判断让位条件是否仍成立
        private int _yieldInvalidTicks = 0; // 让位条件连续失效计数（过滤加载/切换的瞬时闪断，达阈值才恢复）
        private const int YieldRecoverTicks = 6; // 250ms × 6 = 1.5s：Win+D 最小化游戏后侧栏恢复置顶的等待上限
        private DispatcherTimer? _topmostWatchdog; // 常驻置顶看门狗：周期自检 topmost 位，兜底无消息的摘除路径（#52）
        private RECT? _lastSetPosRc; // 最近一次 SETPOS 注册的 band 矩形：重定位时矩形未变则跳过重复注册，切断 ABN_POSCHANGED 自激循环
        private DispatcherTimer? _posChangedTimer; // ABN_POSCHANGED 防抖定时器：shell 工作区落定后延迟重定位一次
        private DispatcherTimer? _settleTimer; // 注册落定自查：explorer 任务栏重建滞后于拓扑变化时 rcWork 短暂等于整屏，落定后补算一次

        #endregion

        #region Public Methods

        /// <summary>
        /// 注册 AppBar 并停靠窗口到指定边缘
        /// </summary>
        public void RegisterAppBar()
        {
            if (IsAppBarRegistered) return;

            _hwndSource = (HwndSource)PresentationSource.FromVisual(this);
            if (_hwndSource == null) return;

            var hwnd = new WindowInteropHelper(this).Handle;
            _registeredHwnd = hwnd; // 保存句柄用于关闭时注销

            // 注册回调消息
            _callbackMessageId = NativeMethods.RegisterWindowMessage("SideDesk_AppBarMessage");

            // 注册 AppBar
            var data = CreateAppBarData(hwnd);
            data.uCallbackMessage = _callbackMessageId;
            NativeMethods.SHAppBarMessage(AppBarMessage.ABM_NEW, ref data);
            
            Framework.RuntimeLog.Debug($"[AppBar] ABM_NEW registered - hwnd={hwnd}");
            LogEvent($"AppBarRegistered - hwnd={hwnd}");

            IsAppBarRegistered = true;
            _lastSetPosRc = null; // 新注册：band 尚未建立，首次 SETPOS 不可跳过

            // 设置位置
            PositionAppBar();

            // 注册落定自查：插拔屏时 explorer 任务栏重建可能滞后于拓扑变化，注册瞬间 rcWork 短暂
            // 等于整屏（实测接电视时 B=1440），侧栏按全高注册盖住任务栏；shell 落定后补算一次自愈
            StartSettleWatch();

            // 添加消息 Hook
            _hwndSource.AddHook(AppBarWndProc);

            // 启动自查（fixes #35）：游戏先全屏、SideDesk 后注册时 ABN_FULLSCREENAPP 早已广播且不会补发——
            // 主动扫描本屏是否已有全屏窗口，有则直接让位（不依赖前台：启动期前台归属可能已被自身启动流程抢占）
            var fsWin = DetectFullscreenWindowOnMonitor(hwnd);
            if (fsWin != IntPtr.Zero)
            {
                Framework.RuntimeLog.Info("AppBar", $"fullscreen window already on this monitor at startup (hwnd={fsWin}), yielding");
                YieldToFullscreenBottom(hwnd, fsWin);   // 触发窗 = 扫到的全屏窗（非前台窗）
            }

            // 锁定位置防止拖动
            LockPosition();

            // 注册前窗口期（Loaded 前后）守卫尚未挂上，若已被 Win+D 等摘除置顶，此处一并自愈
            EnsureTopmost(hwnd);

            // 启动常驻置顶看门狗：Win+D 摘除 topmost 不伴随任何窗口消息（实测 #52），
            // 事件触发点（WINDOWPOSCHANGED/ABN_POSCHANGED）可能永远等不到，周期自检兜底
            StartTopmostWatchdog();

            // 挂 shell 可观测性：explorer 死亡-重启后旧 AppBar 注册表随旧 shell 消失，
            // 需按事件重新注册；挂起恢复需重定位（见 OnShellChanged）
            Services.ExplorerShellWatcher.Start();
            Services.ExplorerShellWatcher.ShellChanged += OnShellChanged;
        }

        /// <summary>
        /// 注销 AppBar，释放保留的屏幕空间
        /// </summary>
        public void UnregisterAppBar()
        {
            if (!IsAppBarRegistered) return;

            Services.ExplorerShellWatcher.ShellChanged -= OnShellChanged;
            _topmostWatchdog?.Stop();
            _topmostWatchdog = null;
            _posChangedTimer?.Stop();
            _posChangedTimer = null;
            _settleTimer?.Stop();
            _settleTimer = null;
            _lastSetPosRc = null;

            Framework.RuntimeLog.Debug($"[AppBar] UnregisterAppBar called");
            LogEvent("AppBarUnregister");

            UnlockPosition();

            _hwndSource?.RemoveHook(AppBarWndProc);

            // 使用保存的句柄，避免窗口关闭后 Handle 已无效
            var hwnd = _registeredHwnd != IntPtr.Zero ? _registeredHwnd : new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var data = CreateAppBarData(hwnd);
                NativeMethods.SHAppBarMessage(AppBarMessage.ABM_REMOVE, ref data);
                Framework.RuntimeLog.Debug($"[AppBar] ABM_REMOVE called with hwnd={hwnd}");
                LogEvent($"AppBarRemoved - hwnd={hwnd}");
            }

            _registeredHwnd = IntPtr.Zero;
            IsAppBarRegistered = false;
        }

        /// <summary>
        /// 重新计算并应用 AppBar 位置
        /// </summary>
        public void PositionAppBar()
        {
            if (!IsAppBarRegistered) return;
            if (_isPositioning) return; // 防止重入

            try
            {
                _isPositioning = true;

                var hwnd = new WindowInteropHelper(this).Handle;
                var (monitorHandle, monitor) = GetTargetMonitorEx();

                // 使用 rcMonitor（完整显示器区域）计算左右边界
                // 使用 rcWork 的上下边界（避开任务栏）
                var monitorRect = monitor.rcMonitor;
                var workArea = monitor.rcWork;

                // 先取目标屏 DPI：AppBarWidth 为逻辑像素(DIP)恒定，注册给系统的物理宽度 = DIP * 该屏缩放，
                // 保证高 DPI 屏上逻辑宽度不缩小（否则 150% 屏内容/字体被挤压）
                GetMonitorDpi(monitorHandle, out double dpiX, out double dpiY);
                double scaleX = dpiX / 96.0;
                double scaleY = dpiY / 96.0;
                int appBarWidthPhysical = (int)Math.Round(AppBarWidth * scaleX);

                Framework.RuntimeLog.Debug($"[AppBar] Monitor: L={monitorRect.Left} T={monitorRect.Top} R={monitorRect.Right} B={monitorRect.Bottom}");
                Framework.RuntimeLog.Debug($"[AppBar] WorkArea: L={workArea.Left} T={workArea.Top} R={workArea.Right} B={workArea.Bottom}");

                // 计算 AppBar 占用区域（物理像素）
                var data = CreateAppBarData(hwnd);
                data.uEdge = DockSide == DockEdge.Left ? AppBarEdge.ABE_LEFT : AppBarEdge.ABE_RIGHT;

                if (DockSide == DockEdge.Left)
                {
                    data.rc.Left = monitorRect.Left;
                    data.rc.Top = workArea.Top;
                    data.rc.Right = monitorRect.Left + appBarWidthPhysical;
                    data.rc.Bottom = workArea.Bottom;
                }
                else
                {
                    data.rc.Left = monitorRect.Right - appBarWidthPhysical;
                    data.rc.Top = workArea.Top;
                    data.rc.Right = monitorRect.Right;
                    data.rc.Bottom = workArea.Bottom;
                }

                Framework.RuntimeLog.Debug($"[AppBar] Before QUERYPOS: L={data.rc.Left} T={data.rc.Top} R={data.rc.Right} B={data.rc.Bottom}");

                // 保存期望矩形：当系统 AppBar 协调失败返回无效矩形时用于回退，
                // 避免窗口停留在初始的居中大尺寸位置
                RECT expectedRc = data.rc;

                // 查询位置；SETPOS 按「矩形未变则跳过」注册：ABN_POSCHANGED 驱动的重定位若每次
                // 都 SETPOS，会再回声一条通知形成自激循环（原项目为此直接禁用 POSCHANGED 重定位，
                // 结果插拔屏撞上陈旧工作区时全高 band 永不自愈、盖住任务栏）；跳过重复注册后
                // 循环收敛于「矩形一致 → 不注册 → 无通知」，窗口定位仍照常应用
                NativeMethods.SHAppBarMessage(AppBarMessage.ABM_QUERYPOS, ref data);
                Framework.RuntimeLog.Debug($"[AppBar] After QUERYPOS: L={data.rc.Left} T={data.rc.Top} R={data.rc.Right} B={data.rc.Bottom}");

                if (SameRect(_lastSetPosRc, data.rc))
                {
                    Framework.RuntimeLog.Debug("[AppBar] band unchanged, skip SETPOS");
                }
                else
                {
                    NativeMethods.SHAppBarMessage(AppBarMessage.ABM_SETPOS, ref data);
                    _lastSetPosRc = data.rc;
                    Framework.RuntimeLog.Debug($"[AppBar] After SETPOS: L={data.rc.Left} T={data.rc.Top} R={data.rc.Right} B={data.rc.Bottom}");
                }

                // 系统返回无效矩形时回退到期望矩形，确保窗口仍停靠到屏幕边缘
                if (data.rc.Width <= 0 || data.rc.Height <= 0)
                {
                    Framework.RuntimeLog.Debug("[AppBar] SETPOS returned invalid rect, falling back to expected rect");
                    LogEvent($"PositionAppBar fallback - expected L={expectedRc.Left} T={expectedRc.Top} R={expectedRc.Right} B={expectedRc.Bottom}");
                    data.rc = expectedRc;
                    // 回退矩形必须重新注册给系统，否则工作区不会为 AppBar 保留空间，
                    // 最大化窗口将占满整屏并覆盖侧边栏（副屏坐标异常时易触发）
                    NativeMethods.SHAppBarMessage(AppBarMessage.ABM_SETPOS, ref data);
                    _lastSetPosRc = data.rc;
                }

                Framework.RuntimeLog.Debug($"[AppBar] DPI: {dpiX}x{dpiY}, Scale: {scaleX}x{scaleY}");

                // 移动窗口到 AppBar 位置（转换为 WPF 逻辑像素）
                double newLeft = data.rc.Left / scaleX;
                double newTop = data.rc.Top / scaleY;
                double newWidth = data.rc.Width / scaleX;
                double newHeight = data.rc.Height / scaleY;
                Framework.RuntimeLog.Debug($"[AppBar] Window pos: Left={newLeft} Top={newTop} Width={newWidth} Height={newHeight}");

                UnlockPosition();
                this.Left = newLeft;
                this.Top = newTop;
                this.Width = newWidth;
                this.Height = newHeight;
                LockPosition();

                // 位置重算后宽度已恢复为 AppBarWidth，同步重置悬停展开标记，
                // 避免分辨率变化等场景下标记与真实宽度不一致导致后续收回失效
                _isHoverExpanded = false;
            }
            finally
            {
                _isPositioning = false;
            }
        }

        /// <summary>
        /// 鼠标悬停展开/收回视觉宽度。仅调整窗口 Left/Width，不重新注册 AppBar。
        /// 右屏保持外侧边缘固定、向屏幕内侧延伸；左屏 Left 不变。
        /// </summary>
        public void SetHoverExpanded(bool expanded)
        {
            if (!IsAppBarRegistered || expanded == _isHoverExpanded) return;

            var (monitorHandle, monitor) = GetTargetMonitorEx();
            GetMonitorDpi(monitorHandle, out double dpiX, out _);
            double scaleX = dpiX / 96.0;

            var monitorRect = monitor.rcMonitor;

            // 逻辑像素(DIP)恒定，物理 = DIP * scale（与 PositionAppBar 一致）
            int targetLogical = expanded ? ExpandedWidth : AppBarWidth;
            int targetPhysical = (int)Math.Round(targetLogical * scaleX);
            double targetWidthLogical = targetLogical;

            UnlockPosition();

            // 右屏：外侧固定，向内延伸（重新计算 Left，非增量累加）
            if (DockSide == DockEdge.Right)
                this.Left = (monitorRect.Right - targetPhysical) / scaleX;

            this.Width = targetWidthLogical;

            LockPosition();

            _isHoverExpanded = expanded;
        }

        /// <summary>
        /// 计算“贴着本侧边栏弹出”的浮窗左边缘 X 坐标（DIP）：
        /// 左停靠 → 浮窗在侧边栏右侧；右停靠 → 浮窗在侧边栏左侧（减去浮窗宽度）。
        /// 保证浮窗始终落在被点击侧边栏所在的显示器，而不是弹到相邻显示器/屏幕外。
        /// </summary>
        /// <param name="flyoutWidth">浮窗自身宽度（DIP），右停靠时用于向左偏移</param>
        public double GetFlyoutLeft(double flyoutWidth)
            => DockSide == DockEdge.Left ? Left + Width : Left - flyoutWidth;

        #endregion

        #region Window Overrides

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // 设置窗口样式：工具窗口（不在任务栏/Alt+Tab显示）
            var hwnd = new WindowInteropHelper(this).Handle;
            long style = NativeMethods.GetWindowLongPtr(hwnd, WindowLongIndex.GWL_EXSTYLE);
            style |= WindowStyleEx.WS_EX_TOOLWINDOW;
            NativeMethods.SetWindowLongPtr(hwnd, WindowLongIndex.GWL_EXSTYLE, style);

            // 禁止 Aero Peek 遮挡
            int excludeFromPeek = 1;
            NativeMethods.DwmSetWindowAttribute(hwnd, 12 /* DWMWA_EXCLUDED_FROM_PEEK */, ref excludeFromPeek, sizeof(int));
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // 确保关闭前释放 AppBar
            Framework.RuntimeLog.Debug($"[AppBarWindow] OnClosing - Reason: {e}");
            LogEvent("OnClosing");
            UnregisterAppBar();
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            Framework.RuntimeLog.Debug($"[AppBarWindow] OnClosed");
            LogEvent("OnClosed");
            UnregisterAppBar();
            base.OnClosed(e);
        }

        #endregion
        
        #region Logging
        
        /// <summary>
        /// 记录窗口事件到日志
        /// </summary>
        private void LogEvent(string eventName)
        {
            try
            {
                string timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
                string logLine = $"[{timestamp}] [AppBarWindow] {eventName} - Title={Title}, Handle={new System.Windows.Interop.WindowInteropHelper(this).Handle}";
                
                Framework.RuntimeLog.Debug(logLine);
                
                // 写入文件日志
                string logDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SideDesk",
                    "Logs");
                System.IO.Directory.CreateDirectory(logDir);
                
                string logFile = System.IO.Path.Combine(logDir, "window.log");
                System.IO.File.AppendAllText(logFile, logLine + Environment.NewLine);
            }
            catch { }
        }
        
        #endregion

        #region Private Methods

        /// <summary>
        /// 判断"当前全屏的应用"（前台窗口）是否与自身 AppBar 在同一显示器——
        /// ABN_FULLSCREENAPP 是全局通知，不分屏；副屏放全屏视频时主屏侧栏不应让位。
        /// 以两窗口各自所在的显示器句柄做同源比较。
        /// </summary>
        private bool IsFullscreenAppOnMyMonitor(IntPtr myHwnd)
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == myHwnd) return false; // 自己不可能是全屏触发者
                // 显示桌面/任务视图的 shell 全屏宿主（explorer 进程，如「任务切换」窗）不算全屏应用：
                // 第二次 Win+D 恢复窗口时伴随 ABN_FULLSCREENAPP(entering)（实测 #52），误判会让侧栏沉底数秒
                NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid != 0)
                {
                    try
                    {
                        var fgProc = System.Diagnostics.Process.GetProcessById((int)fgPid).ProcessName;
                        if (fgProc.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return false;
                    }
                    catch { /* 进程已退出等：继续按显示器比较判断 */ }
                }
                var fgMon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var myMon = NativeMethods.MonitorFromWindow(myHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                return fgMon != IntPtr.Zero && fgMon == myMon;
            }
            catch { return false; }   // 判断失败视为不同屏（保守：不让位，保持侧栏可见）
        }

        /// <summary>
        /// 屏幕扫描版全屏检测：本屏是否存在覆盖 ≥95% 显示器区域的可见窗口（游戏/全屏视频）。
        /// 与前台版的差异：不依赖前台归属——启动自查时前台可能已被自身启动流程抢占（issue #35）。
        /// 排除自身进程窗口与系统壳层（桌面/任务栏）。
        /// </summary>
        private IntPtr DetectFullscreenWindowOnMonitor(IntPtr myHwnd)
        {
            var myMon = NativeMethods.MonitorFromWindow(myHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (myMon == IntPtr.Zero) return IntPtr.Zero;
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(myMon, ref mi)) return IntPtr.Zero;

            IntPtr found = IntPtr.Zero;
            NativeMethods.EnumWindows((h, _) =>
            {
                if (h == myHwnd || !NativeMethods.IsWindowVisible(h)) return true;
                NativeMethods.GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)Environment.ProcessId) return true; // 自身其他 bar 不算游戏（托管 API，免 P/Invoke）

                // 系统级"假全屏"层排除：壳层（桌面/任务栏）恒覆盖全屏；
                // IME 宿主（TextInputHost/CoreWindow）与显卡覆盖层（NVIDIA Overlay 等）
                // rect 同样四边顶满但非可交互窗口——实测本机常驻（issue #35 取证），不排除会让侧栏永远不起。
                int ex = NativeMethods.GetWindowLong(h, -20 /* GWL_EXSTYLE */);
                if ((ex & 0x08000000) != 0) return true;  // WS_EX_NOACTIVATE：IME/覆盖层特征
                if ((ex & 0x00000020) != 0) return true;  // WS_EX_TRANSPARENT：点击穿透层
                var sb = new System.Text.StringBuilder(64);
                NativeMethods.GetClassName(h, sb, 64);
                var cls = sb.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                    or "Windows.UI.Core.CoreWindow"          // IME 宿主 TextInputHost 等
                    or "CEF-OSC-WIDGET"                      // NVIDIA Overlay
                    or "Xaml_WindowedPopupClass") return true;

                NativeMethods.GetWindowRect(h, out var r);
                // 真全屏 = 覆盖整个 monitor（含任务栏区域）；普通最大化窗口只覆盖 work area
                // （Bottom 停在任务栏上沿，差 ~48px），按面积比 ≥95% 会误判最大化窗口为全屏。
                // 用 8px 容差比对四边：横纵都顶满 monitor 边界才算全屏。
                const int Tolerance = 8;
                if (r.Left <= mi.rcMonitor.Left + Tolerance && r.Right >= mi.rcMonitor.Right - Tolerance &&
                    r.Top <= mi.rcMonitor.Top + Tolerance && r.Bottom >= mi.rcMonitor.Bottom - Tolerance)
                {
                    found = h;
                    return false; // 找到即停
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>置底让位（含 PreventMoveHook 放行包裹；幂等可重复调用）</summary>
        private void YieldToFullscreenBottom(IntPtr hwnd, IntPtr trigger)
        {
            // 记录触发本次让位的窗口，供看门狗判活（#52）。**必须由调用方给出**：
            // 启动自查是按屏幕扫描判定让位的，此时全屏窗未必是前台窗——若在此盲取
            // GetForegroundWindow()，看门狗会把「触发窗不是全屏」判为条件失效而撤销让位
            // （实测：侧栏让位 3 秒后又盖回游戏上，#35 的修复被看门狗抵消）。
            _yieldTriggerHwnd = trigger;
            _allowZOrderChange = true;
            try
            {
                NativeMethods.SetWindowPos(hwnd, HwndConstants.HWND_BOTTOM, 0, 0, 0, 0,
                    SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE | SetWindowPosFlags.SWP_NOACTIVATE);
                _fullscreenYielded = true;
            }
            finally { _allowZOrderChange = false; }
        }

        /// <summary>全屏退出后恢复常驻置顶（与 MainWindow.xaml Topmost=True 一致）</summary>
        private void RestoreTopmostAfterFullscreen(IntPtr hwnd)
        {
            _allowZOrderChange = true;
            try
            {
                NativeMethods.SetWindowPos(hwnd, HwndConstants.HWND_TOPMOST, 0, 0, 0, 0,
                    SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE | SetWindowPosFlags.SWP_NOACTIVATE);
            }
            finally { _allowZOrderChange = false; }
            _fullscreenYielded = false;
            _yieldTriggerHwnd = IntPtr.Zero;   // 让位结束：清触发窗，看门狗不再据此判活（#52）
            _yieldInvalidTicks = 0;
            Framework.RuntimeLog.Debug("[AppBar] 全屏让位结束（退出通知或看门狗自检），恢复常驻置顶");
            LogEvent("FullscreenYieldRestored");
        }

        private APPBARDATA CreateAppBarData(IntPtr hwnd)
        {
            var data = new APPBARDATA();
            data.cbSize = Marshal.SizeOf(data);
            data.hWnd = hwnd;
            return data;
        }

        private IntPtr AppBarWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Win+D 显示桌面等场景可能发送 SC_MINIMIZE，AppBar 侧边栏不应被最小化，直接拦截
            if (msg == WindowMessage.WM_SYSCOMMAND && wParam.ToInt32() == SysCommand.SC_MINIMIZE)
            {
                handled = true;
                return IntPtr.Zero;
            }

            // 常驻置顶守卫（#52）：Win+D 显示桌面会把非任务栏窗口从置顶层摘除——异步且不伴随任何
            // 窗口消息（WM_WINDOWPOSCHANGING 拦截不到，实测见 #52），之后被任意普通窗口盖住"消失"。
            // 策略：能拦的拦（Z 序摘除方向），拦不了的靠 EnsureTopmost 自愈（多触发点 + 看门狗兜底）。
            // 自身全屏让位/恢复置顶经 _allowZOrderChange 放行，不进此守卫。
            if (!_allowZOrderChange)
            {
                if (msg == WindowMessage.WM_WINDOWPOSCHANGING)
                {
                    // 拦截"摘除置顶"方向的 Z 序变更（HWND_NOTOPMOST / HWND_BOTTOM），追加 SWP_NOZORDER 保住置顶；
                    // 置顶带内重排（HWND_TOP 等）不受影响
                    var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                    if (IsTopmostRemoval(pos))
                    {
                        pos.flags |= SetWindowPosFlags.SWP_NOZORDER;
                        Marshal.StructureToPtr(pos, lParam, true);
                    }
                }
                else if (msg == WindowMessage.WM_WINDOWPOSCHANGED)
                {
                    // 自愈触发点之一：topmost 若经其他路径丢失（守卫挂上前被摘除等），借位置变化时机恢复
                    EnsureTopmost(hwnd);
                }
            }

            if (msg == _callbackMessageId)
            {
                int notify = wParam.ToInt32();
                switch (notify)
                {
                    case AppBarNotify.ABN_POSCHANGED:
                        // Win+D 显示桌面会伴随此通知（实测约 100ms 后到达），顺带自检 topmost 位
                        EnsureTopmost(hwnd);
                        // shell 工作区变化（任务栏重建/移动、其他 appbar 增减）：防抖后重定位。
                        // 原项目为避免自激循环直接禁用重定位，结果插拔屏撞上陈旧工作区（explorer
                        // 任务栏重建滞后于拓扑变化，rcWork 短暂等于整屏）时全高 band 永不自愈、
                        // 盖住任务栏（实测接电视）；现配合 SameRect 跳过重复 SETPOS 注册，循环收敛
                        Framework.RuntimeLog.Debug("[AppBar] ABN_POSCHANGED received, scheduling reposition");
                        SchedulePositionRefresh();
                        break;

                    case AppBarNotify.ABN_FULLSCREENAPP:
                        // 全屏让位（ABN_FULLSCREENAPP 是全局通知，不区分显示器）：
                        // 只对"与自身同屏"的全屏应用让位——副屏放全屏视频不应把主屏侧栏压底；
                        // 且只在自己让过位后才恢复置顶，避免虚假恢复干扰 Z 序。
                        // 决策收敛到 AppBarFullscreenPolicy（与启动自查共用，两路行为一致，fixes #35）；
                        // 退出通知可能不来（如 Win+D 最小化游戏时实测缺席）→ 看门狗让位自检兜底恢复（#52）
                        bool fullscreenEntering = lParam.ToInt64() != 0;
                        switch (AppBarFullscreenPolicy.Decide(fullscreenEntering, IsFullscreenAppOnMyMonitor(hwnd), _fullscreenYielded))
                        {
                            case AppBarFullscreenAction.Yield:
                                // 通知路径由前台全屏窗触发，触发窗取前台窗（#52 判活依据）
                                YieldToFullscreenBottom(hwnd, NativeMethods.GetForegroundWindow());
                                break;
                            case AppBarFullscreenAction.Restore:
                                RestoreTopmostAfterFullscreen(hwnd);
                                break;
                        }
                        break;
                }
                handled = true;
            }

            return IntPtr.Zero;
        }

        /// <summary>
        /// shell 可观测性事件处理（explorer 挂起/死亡-重启的 rect 重处理入口）：
        /// Restarted——新 shell 不认识旧 band，工作区不再为本侧保留空间（最大化窗口盖住侧栏），
        ///          必须注销再注册（ABM_REMOVE+ABM_NEW+SETPOS）重建 band，注册落定自查兼盖任务栏重建滞后窗；
        /// HangRecovered——挂起期间 rcWork 可能陈旧，恢复后防抖重定位一次（SameRect 收敛，常态零副作用）。
        /// 事件由线程池线程发出，此处 marshal 回 UI 线程。
        /// </summary>
        private void OnShellChanged(Services.ExplorerShellWatcher.ShellChangeKind kind)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnShellChanged(kind)));
                return;
            }
            if (!IsAppBarRegistered) return;
            switch (kind)
            {
                case Services.ExplorerShellWatcher.ShellChangeKind.Restarted:
                    Framework.RuntimeLog.Info("AppBar", "explorer restarted, re-registering appbar to reclaim band");
                    LogEvent("ShellRestartedReRegister");
                    UnregisterAppBar();
                    RegisterAppBar();
                    break;
                case Services.ExplorerShellWatcher.ShellChangeKind.HangRecovered:
                    Framework.RuntimeLog.Info("AppBar", "explorer recovered from hang, scheduling reposition");
                    LogEvent("ShellHangRecoveredReposition");
                    SchedulePositionRefresh();
                    break;
            }
        }

        /// <summary>ABN_POSCHANGED 防抖重定位：任务栏重建期间通知成串到达，300ms 防抖收敛后重算一次。</summary>
        private void SchedulePositionRefresh()
        {
            if (_posChangedTimer == null)
            {
                _posChangedTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _posChangedTimer.Tick += (_, _) =>
                {
                    _posChangedTimer?.Stop();
                    _posChangedTimer = null;
                    PositionAppBar();
                };
            }
            _posChangedTimer.Stop();
            _posChangedTimer.Start();
        }

        /// <summary>
        /// 注册落定自查（一次性 1.5s）：插拔屏时 explorer 任务栏重建可能滞后于拓扑变化，注册瞬间
        /// rcWork 短暂等于整屏（实测接电视时 B=1440），侧栏按全高注册盖住任务栏；若 shell 落定
        /// 过程未补发 ABN_POSCHANGED，此处兜底重算一次（矩形未变时跳过 SETPOS，常态零副作用）。
        /// </summary>
        private void StartSettleWatch()
        {
            _settleTimer?.Stop();
            _settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _settleTimer.Tick += (_, _) =>
            {
                _settleTimer?.Stop();
                _settleTimer = null;
                PositionAppBar();
            };
            _settleTimer.Start();
        }

        /// <summary>两矩形是否完全一致（纯函数便于单测）：重定位时据此跳过重复 SETPOS 注册，切断自激循环。</summary>
        internal static bool SameRect(RECT? a, RECT b)
            => a.HasValue
               && a.Value.Left == b.Left && a.Value.Top == b.Top
               && a.Value.Right == b.Right && a.Value.Bottom == b.Bottom;

        private void LockPosition()
        {
            if (_isMoveLocked || _hwndSource == null) return;
            _isMoveLocked = true;
            _hwndSource.AddHook(PreventMoveHook);
        }

        private void UnlockPosition()
        {
            if (!_isMoveLocked || _hwndSource == null) return;
            _isMoveLocked = false;
            _hwndSource.RemoveHook(PreventMoveHook);
        }

        private IntPtr PreventMoveHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WindowMessage.WM_WINDOWPOSCHANGING)
            {
                // 自身主动发起的操作（全屏让位）：完全放行
                if (_allowZOrderChange)
                    return IntPtr.Zero;

                // AppBar 位置锁定：防止被拖动移位、防止被隐藏。
                // 常驻 topmost（MainWindow.xaml Topmost=True）后侧边栏处于置顶层，Win+D 不会再把它压到桌面下，
                // 故不再需要 Z 序下压拦截 / burst 重呈现那套动态恢复逻辑。
                var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                pos.flags |= SetWindowPosFlags.SWP_NOMOVE; // 防止位置被改
                pos.flags &= ~0x0080u; // 清除 SWP_HIDEWINDOW，防止被隐藏
                Marshal.StructureToPtr(pos, lParam, true);
            }
            return IntPtr.Zero;
        }


        /// <summary>返回目标显示器的句柄+信息（句柄用于查该屏 DPI，保证 DPI 与坐标同源）。</summary>
        private (IntPtr handle, MONITORINFO info) GetTargetMonitorEx()
        {
            var monitors = new List<(IntPtr handle, MONITORINFO info)>();

            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT pRect, int dwData) =>
            {
                var info = new MONITORINFO();
                info.cbSize = Marshal.SizeOf<MONITORINFO>();
                NativeMethods.GetMonitorInfo(hMonitor, ref info);
                monitors.Add((hMonitor, info));
                return true;
            }, 0);

            // 按主显示器优先排序
            var sorted = monitors.OrderByDescending(m => m.info.dwFlags & 1).ToList();

            int index = Math.Min(ScreenIndex, sorted.Count - 1);
            return sorted[index];
        }

        private MONITORINFO GetTargetMonitor() => GetTargetMonitorEx().info;

        /// <summary>查询指定显示器句柄的 DPI。必须传入与坐标同源的 monitor 句柄（见 GetTargetMonitorEx），
        /// 不可再按 ScreenIndex 独立枚举——枚举顺序不保证与排序后的目标屏一致，异 DPI 多屏下会取错屏导致定位错乱。</summary>
        private void GetMonitorDpi(IntPtr hMonitor, out double dpiX, out double dpiY)
        {
            dpiX = 96;
            dpiY = 96;

            try
            {
                NativeMethods.GetDpiForMonitor(hMonitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out uint dy);
                dpiX = dx;
                dpiY = dy;
            }
            catch
            {
                // 回退到 96 DPI
            }
        }

        #endregion
    }

    public enum DockEdge
    {
        Left,
        Right
    }

    public enum LayoutMode
    {
        // 顺序不可重排：旧版 settings.json 以整数序列化枚举（Left=0/Right=1/Both=2），
        // 新增的 None 必须追加在末尾，否则会使旧配置的 Left 被误读为 None。
        Left,
        Right,
        Both,
        None
    }

    /// <summary>
    /// 单个物理显示器信息（供多屏停靠配置使用）
    /// </summary>
    public struct MonitorDisplayInfo
    {
        public bool IsPrimary;
        public int PixelWidth;
        public int PixelHeight;
    }

    /// <summary>
    /// 枚举所有物理显示器，按「主显示器优先」排序返回，
    /// 顺序与 <see cref="AppBarWindow"/> 的 ScreenIndex/GetTargetMonitor 保持一致。
    /// </summary>
    public static class MonitorEnumerator
    {
        public static List<MonitorDisplayInfo> GetMonitorsPrimaryFirst()
        {
            var monitors = new List<MONITORINFO>();

            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                (IntPtr hMonitor, IntPtr hdc, ref RECT pRect, int dwData) =>
                {
                    var info = new MONITORINFO();
                    info.cbSize = Marshal.SizeOf<MONITORINFO>();
                    if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
                        monitors.Add(info);
                    return true;
                }, 0);

            // 主显示器优先（MONITORINFOF_PRIMARY = 1），与 GetTargetMonitor 排序一致
            return monitors
                .OrderByDescending(m => m.dwFlags & 1)
                .Select(m => new MonitorDisplayInfo
                {
                    IsPrimary = (m.dwFlags & 1) != 0,
                    PixelWidth = m.rcMonitor.Width,
                    PixelHeight = m.rcMonitor.Height
                })
                .ToList();
        }
    }
}
