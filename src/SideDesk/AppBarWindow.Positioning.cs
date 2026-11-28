// ============================================================================
// AppBarWindow.Positioning.cs — AppBar 停靠定位与重定位子系统（自 AppBarWindow.cs 迁出）
// 内容：band 矩形计算与 SETPOS 注册（矩形未变则跳过，切断 ABN_POSCHANGED 自激循环）、
//       ABN_POSCHANGED 防抖重定位、注册落定自查、SameRect 判定。
// 迁出原因：ADR-0011 要求巨类「只减不增」；#186 为修插拔屏陈旧工作区压任务栏给主文件加了
//       70 行，本子系统自成一域，整块迁出以恢复冻结基线（#189）。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SideDesk;

public partial class AppBarWindow   // 基类由主声明给出，partial 不重复（门禁按 `: Window` 计数）
{
        private RECT? _lastSetPosRc; // 最近一次 SETPOS 注册的 band 矩形：重定位时矩形未变则跳过重复注册，切断 ABN_POSCHANGED 自激循环
        private DispatcherTimer? _posChangedTimer; // ABN_POSCHANGED 防抖定时器：shell 工作区落定后延迟重定位一次
        private DispatcherTimer? _settleTimer; // 注册落定自查：explorer 任务栏重建滞后于拓扑变化时 rcWork 短暂等于整屏，落定后补算一次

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

        // ---- 显示器/DPI 查询辅助（自 AppBarWindow.cs 拆入，与 PositionAppBar 同处；ADR-0011 巨类只减不增，#274 步骤 2）----

        /// <summary>返回目标显示器的句柄+信息（句柄用于查该屏 DPI，保证 DPI 与坐标同源）。</summary>
        internal (IntPtr handle, MONITORINFO info) GetTargetMonitorEx()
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
        internal void GetMonitorDpi(IntPtr hMonitor, out double dpiX, out double dpiY)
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
}
