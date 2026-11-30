using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SideDesk.Windows;

/// <summary>
/// AppBar 窗口的**悬停展开/收起**驱动（ADR-0011/巨类聚合上限下从 MainWindow 拆出的真职责，
/// 而不是 partial 切片——自身是小类，不与窗口类聚合计数）：按停靠侧的悬停配置起停一个 120ms
/// 计时器，用光标是否落在窗口上决定展开（<see cref="AppBarWindow.ExpandedWidth"/>）或收回。
///
/// <para><b>#693</b>：弹出层（右键菜单/下拉/提示）是独立窗口——只按窗口矩形判「出界」会让侧栏
/// 在用户伸手去点菜单时收起，卡片重排使菜单的放置目标移位、菜单跟着滑走，用户瞄准的那一下点空。
/// 故本进程自有窗口一律算「仍在交互区」。</para>
/// </summary>
public sealed class AppBarHoverTimer : IDisposable
{
    /// <summary>悬停判定间隔：120ms 响应够快，又不至于让光标移动产生高频布局。</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(120);

    private readonly AppBarWindow _window;
    private DispatcherTimer? _timer;

    public AppBarHoverTimer(AppBarWindow window) => _window = window;

    /// <summary>
    /// 按当前 DockSide 重读悬停配置（开关 + 展开宽度），动态起停计时器。
    /// 设置变更后热重载调用。
    /// </summary>
    public void ReloadConfig()
    {
        var app = (App)Application.Current;
        var cfg = app.GetEffectiveMonitorConfig(_window.ScreenIndex, app.GetCurrentDesktopId());
        bool enabled = _window.DockSide == DockEdge.Left ? cfg.LeftHoverEnabled : cfg.RightHoverEnabled;
        int width = _window.DockSide == DockEdge.Left ? cfg.LeftHoverWidth : cfg.RightHoverWidth;

        if (enabled)
        {
            _window.ExpandedWidth = width;
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = Interval };
                _timer.Tick += OnTick;
                _timer.Start();
            }
            return;
        }

        // 禁用：若正处于展开态先收回；零宽模式未注册 AppBar 也可安全隐藏
        _window.SetHoverExpanded(false);
        Stop();
    }

    /// <summary>停掉并释放计时器（窗口关闭时调用；幂等）。</summary>
    public void Stop()
    {
        if (_timer == null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    public void Dispose() => Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        if (_window.AppBarWidth > 0 && !_window.IsAppBarRegistered) return;
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!NativeMethods.GetCursorPos(out var p)) return;
        if (!NativeMethods.GetWindowRect(hwnd, out var r)) return;

        bool inside = p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        if (!inside && IsOverOwnProcessWindow(p)) inside = true;

        // 零宽收起态贴边有一条 2px 可命中矩形；其它软件按住左键框选截图拖到屏幕边缘时，
        // 矩形命中与边缘触发都会把侧栏拽出来遮挡画面。故：零宽 + 尚未浮出 + 左键按下 → 一律不展开。
        // 已浮出时不抑制，避免在浮出面板内按住拖拽（如拖卡片）被误收。
        bool suppressExpand = _window.AppBarWidth == 0 && !_window.IsHoverExpanded && IsLeftButtonDown();
        if (suppressExpand) inside = false;

        if (!inside && _window.AppBarWidth == 0 && !suppressExpand)
        {
            var (_, monitor) = _window.GetTargetMonitorEx();
            inside = AppBarDockMode.IsAtEdge(_window.DockSide, monitor.rcMonitor, monitor.rcWork, p);
        }

        _window.SetHoverExpanded(inside);
    }

    /// <summary>全局左键是否处于按下状态（跨进程物理状态，用于识别其它软件的框选拖拽）。</summary>
    private static bool IsLeftButtonDown() =>
        (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;

    /// <summary>
    /// 光标是否落在本进程自有窗口上（菜单/下拉/提示等弹出层，或本程序其它窗）。
    /// 这些都是「用户仍在与本程序交互」，侧栏不应因此收回。
    /// </summary>
    private static bool IsOverOwnProcessWindow(POINT p)
    {
        var hovered = NativeMethods.WindowFromPoint(p);
        return hovered != IntPtr.Zero
            && NativeMethods.GetWindowThreadProcessId(hovered, out var pid) != 0
            && pid == (uint)Environment.ProcessId;
    }
}
