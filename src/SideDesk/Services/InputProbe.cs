using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;

namespace SideDesk.Services;

/// <summary>
/// 输入/菜单事件探针（观测性基建，#693）：把「一次点击从进进程到触发业务」的链路落进日志，
/// 用来回答 *Wine 下菜单项点不动，事件到底死在哪一层* 这类问题。
///
/// <para><b>为什么是它</b>：#693 的现象是「悬停高亮正常、Click 不触发」——截图和坐标点只能看到结果，
/// 看不到事件去向。本探针按三层留痕：<c>窗口消息</c>（WM_LBUTTONDOWN/UP/MOUSEACTIVATE 是否抵达弹出层）、
/// <c>WPF 输入</c>（MenuItem 的 PreviewMouseDown/Up）、<c>业务触发</c>（Click / ButtonBase.Click）。
/// 三层里断在哪一层，就是问题归属（WPF 弹出层 vs 应用侧）的判据。</para>
///
/// <para><b>零侵入</b>：走 <see cref="EventManager.RegisterClassHandler(System.Type,RoutedEvent,Delegate)"/> 全局类处理器，
/// 不动任何一处菜单构建代码；默认关闭（零开销），经环境变量 <c>SIDEDESK_INPUT_PROBE=1</c> 或
/// test-mode 打开。日志分类 <c>InputProbe</c>，与 E2E 的 ReadAppLog 断言同一条通道。</para>
/// </summary>
public static class InputProbe
{
    /// <summary>探针是否已启用（只装一次处理器）。</summary>
    private static bool _installed;

    /// <summary>探针当前是否记录（关闭时各处理器首行即返回，零开销）。</summary>
    public static bool Enabled { get; private set; }

    /// <summary>
    /// 按环境启用（启动编排的入口）：test-mode 或环境变量 <c>SIDEDESK_INPUT_PROBE=1</c> 时开启。
    /// 启用策略归本类而不是编排层——谁的开关谁自己管，App 侧只留一行调用（#694 巨类只减不增）。
    /// </summary>
    public static void InstallFromEnvironment() =>
        Install(Framework.RuntimeMode.IsTestMode
                || Environment.GetEnvironmentVariable("SIDEDESK_INPUT_PROBE") == "1");

    /// <summary>
    /// 装上探针（幂等）。测试可显式调用以便在进程内用例里复用同一套取证格式。
    /// </summary>
    public static void Install(bool enabled = true)
    {
        Enabled = enabled;
        if (_installed) return;
        _installed = true;

        // 弹出层的开关：定位 PlacementTarget 与实际位置，是「点了没反应」排查的第一跳
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler((s, e) =>
            {
                if (!Enabled) return;
                if (s is not ContextMenu menu) return;
                AttachWindowProbe(menu);
                Framework.RuntimeLog.Debug("InputProbe",
                    $"menu-opened name={Describe(menu.PlacementTarget)} items={menu.Items.Count}");
            }));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
            new RoutedEventHandler((s, e) =>
            {
                if (!Enabled) return;
                Framework.RuntimeLog.Debug("InputProbe", "menu-closed");
            }));

        // 菜单项的两层：按下/抬起（WPF 输入层）与 Click（业务层）
        EventManager.RegisterClassHandler(typeof(MenuItem), Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler((s, e) => LogMenuItem(s, e, "item-mousedown")));
        EventManager.RegisterClassHandler(typeof(MenuItem), Mouse.PreviewMouseUpEvent,
            new MouseButtonEventHandler((s, e) => LogMenuItem(s, e, "item-mouseup")));
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.ClickEvent,
            new RoutedEventHandler((s, e) =>
            {
                if (!Enabled) return;
                if (s is not MenuItem mi) return;
                Framework.RuntimeLog.Debug("InputProbe", $"item-click header={Header(mi)} enabled={mi.IsEnabled}");
            }));

        // 按钮点击：图标钮模板改造（#694）后的回归取证面
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent,
            new RoutedEventHandler((s, e) =>
            {
                if (!Enabled) return;
                if (s is not ButtonBase btn) return;
                Framework.RuntimeLog.Debug("InputProbe",
                    $"button-click name={Name(btn)} content={Describe(btn.Content)} style={StyleName(btn)}");
            }));

        // 探针是显式开启的诊断模式：RuntimeLog 默认 MinLevel=Info 不落盘 Debug，
        // 而链路痕迹天然是 Debug 级。开启时同步放开门槛，否则取证拿不到（探针形同虚设）。
        if (Framework.RuntimeLog.MinLevel > Framework.RuntimeLog.Level.Debug)
            Framework.RuntimeLog.MinLevel = Framework.RuntimeLog.Level.Debug;
        Framework.RuntimeLog.Info("InputProbe", "input probe enabled（MinLevel 已放开到 Debug）");
    }

    /// <summary>
    /// 给弹出层窗口挂 user32 消息钩子：这是 #693 判别「抬起到底有没有到菜单窗」的**决定性**一层——
    /// 若窗口层收到 WM_LBUTTONUP 而 WPF 层没有 Item Click，问题在 WPF 弹出层的捕获/命中；
    /// 若窗口层就没收到，问题在输入投递（Wine 合成输入路径）。
    /// </summary>
    private static void AttachWindowProbe(ContextMenu menu)
    {
        try
        {
            if (PresentationSource.FromVisual(menu) is not HwndSource source) return;
            source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (!Enabled) return IntPtr.Zero;
                switch (msg)
                {
                    case 0x0201: // WM_LBUTTONDOWN
                    case 0x0202: // WM_LBUTTONUP
                    case 0x0207: // WM_LBUTTONDBLCLK
                    case 0x0021: // WM_MOUSEACTIVATE
                    case 0x0084: // WM_NCHITTEST（命中测试：判断点击落点是不是菜单项区）
                        Framework.RuntimeLog.Debug("InputProbe",
                            $"wnd-msg hwnd=0x{hwnd.ToInt64():X} msg=0x{msg:X4} wParam=0x{wParam.ToInt64():X} handled={handled}");
                        break;
                }
                return IntPtr.Zero;
            });
        }
        catch (Exception ex)
        {
            // 探针是诊断件：装不上不能影响菜单本身
            Framework.RuntimeLog.Debug("InputProbe", $"window probe attach failed: {ex.Message}");
        }
    }

    private static void LogMenuItem(object sender, MouseButtonEventArgs e, string tag)
    {
        if (!Enabled) return;
        if (sender is not MenuItem mi) return;
        var p = e.GetPosition(mi);
        Framework.RuntimeLog.Debug("InputProbe",
            $"{tag} header={Header(mi)} enabled={mi.IsEnabled} pos=({p.X:0},{p.Y:0}) changed={e.ChangedButton}");
    }

    private static string Header(MenuItem mi) =>
        mi.Header?.ToString()?.Replace(' ', '_') ?? "(null)";

    private static string Name(FrameworkElement el) => el.Name.Length > 0 ? el.Name : el.GetType().Name;

    private static string StyleName(Control c) => c.Style is { } s ? (s.TargetType.Name) : "default";

    /// <summary>把依赖对象压成可读标签（菜单宿主/按钮内容既可能是元素也可能是字符串）。</summary>
    private static string Describe(object? o) => o switch
    {
        null => "(null)",
        FrameworkElement fe => fe.GetType().Name + (fe.Name.Length > 0 ? "#" + fe.Name : ""),
        Visual => o.GetType().Name,
        _ => o.ToString()!.Replace(' ', '_'),
    };
}
