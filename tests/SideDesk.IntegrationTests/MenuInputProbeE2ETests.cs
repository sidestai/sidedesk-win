using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 菜单点击链路判别（#693 观测性 + 测试基建）：进程内裸 <see cref="ContextMenu"/> + 真鼠标注入
/// （<see cref="MouseInjector"/>=SendInput）→ 断言 <c>MenuItem.Click</c> 触发。
///
/// <para><b>为什么进程内、不启 SideDesk.exe</b>：#693 的现象是「悬停高亮正常、Click 不触发」，
/// 站外 xdotool 点击还叠加坐标竞速（悬停展开/菜单自关/窗口收起都会让坐标失效）。进程内注入
/// 与 UI 状态同步取坐标（<c>PointToScreen</c>），一次跑几秒，且能**区分归属**：
/// 裸菜单点不动 = WPF/Wine 弹出层问题（上游）；裸菜单正常 = 应用侧菜单构建/命中问题。</para>
///
/// <para><b>顺带钉住观测性基建</b>：开启 <see cref="SideDesk.Services.InputProbe"/> 后，
/// 三层链路（窗口消息 / WPF 输入 / 业务触发）应落进 app 日志——这是 #693 方案 ① 要的
/// 「user32 消息日志」，真机联调与 E2E 共用同一取证格式。</para>
///
/// <para>⚠️ 真桌面瞬时侵入：注入的鼠标会真的移动指针并点击，避开用户正在操作的窗口。</para>
/// </summary>
[Trait("Category", "Integration")]
public class MenuInputProbeE2ETests : IDisposable
{
    private static readonly string _logDir =
        Path.Combine(Path.GetTempPath(), "sd-menu-e2e-" + Guid.NewGuid().ToString("N"));

    private Thread? _pumpThread;
    private Dispatcher? _pumpDispatcher;

    public MenuInputProbeE2ETests()
    {
        Directory.CreateDirectory(_logDir);
        Framework.RuntimeLog.DirOverride = _logDir;
        SideDesk.Services.InputProbe.Install(true);
    }

    public void Dispose()
    {
        _pumpDispatcher?.Invoke(() => Dispatcher.CurrentDispatcher.InvokeShutdown(), DispatcherPriority.Send);
        _pumpThread?.Join(3000);
        _pumpThread = null;
    }

    /// <summary>
    /// 裸 ContextMenu + 真鼠标点击：这是 #693 的**归属判别**一击。
    /// 菜单用 <c>PlacementTarget + IsOpen=true</c> 打开（与产品 ModuleControl._menuBtn 同款路径）。
    /// </summary>
    [Fact]
    public void 裸菜单_真鼠标点击应触发MenuItem_Click()
    {
        var clicked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new ManualResetEventSlim(false);
        MenuItem? item = null;
        Window? window = null;

        _pumpThread = new Thread(() =>
        {
            window = new Window
            {
                Left = 40, Top = 60, Width = 220, Height = 120,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Title = "menu-input-probe",
            };
            var button = new Button { Content = "open-menu", Width = 120, Height = 30 };
            window.Content = button;

            var menu = new ContextMenu();
            item = new MenuItem { Header = "probe-item" };
            item.Click += (_, _) => clicked.TrySetResult("clicked");
            menu.Items.Add(item);
            button.ContextMenu = menu;

            window.Show();
            // 与产品一致：程序化打开（MoreButton_Click / ModuleControl._menuBtn 都走 IsOpen=true）
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;

            _pumpDispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        _pumpThread.SetApartmentState(ApartmentState.STA);
        _pumpThread.IsBackground = true;
        _pumpThread.Start();

        Assert.True(ready.Wait(10000), "泵线程未就绪");

        // 菜单项测得并已布局后取屏幕坐标（PointToScreen 需要连着 PresentationSource）
        Point screen = default;
        Assert.True(PumpUntil(() =>
        {
            _pumpDispatcher!.Invoke(() =>
            {
                if (item!.IsLoaded && item.ActualWidth > 0)
                    screen = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
            }, DispatcherPriority.Background);
            return screen.X > 0;
        }, 10000), "菜单项未布局（或不在屏幕上）");

        // 真鼠标点击（SendInput：移动+按下+抬起，一次注入消除竞速）
        MouseInjector.Click((int)screen.X, (int)screen.Y);

        var fired = clicked.Task.Wait(8000);
        Assert.True(fired,
            "裸菜单的 MenuItem.Click 未触发——若此处红，问题在 WPF 弹出层/输入投递（Wine），不是应用侧菜单构建；" +
            $"探针链路见日志目录 {_logDir}");
    }

    /// <summary>观测性基建回归：开启探针后，点击链路的三层痕迹应落进日志（供 ReadAppLog 断言）。</summary>
    [Fact]
    public void InputProbe_应把菜单点击的链路痕迹落进日志()
    {
        var ready = new ManualResetEventSlim(false);
        MenuItem? item = null;

        _pumpThread = new Thread(() =>
        {
            var window = new Window
            {
                Left = 300, Top = 300, Width = 220, Height = 120,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Title = "probe-log",
            };
            var button = new Button { Content = "open-menu", Width = 120, Height = 30 };
            window.Content = button;
            var menu = new ContextMenu();
            item = new MenuItem { Header = "probe-item" };
            menu.Items.Add(item);
            button.ContextMenu = menu;
            window.Show();
            menu.PlacementTarget = button;
            menu.IsOpen = true;

            _pumpDispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        _pumpThread.SetApartmentState(ApartmentState.STA);
        _pumpThread.IsBackground = true;
        _pumpThread.Start();
        Assert.True(ready.Wait(10000), "泵线程未就绪");

        Point screen = default;
        Assert.True(PumpUntil(() =>
        {
            _pumpDispatcher!.Invoke(() =>
            {
                if (item!.IsLoaded && item.ActualWidth > 0)
                    screen = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
            }, DispatcherPriority.Background);
            return screen.X > 0;
        }, 10000), "菜单项未布局");

        MouseInjector.Click((int)screen.X, (int)screen.Y);

        // 断言探针至少记到「菜单打开」这一跳（窗口消息/输入层细节随平台可达性浮动，不作硬断言）
        var logPath = Framework.RuntimeLog.FilePath;
        var deadline = DateTime.UtcNow.AddSeconds(8);
        var found = false;
        while (DateTime.UtcNow < deadline && !found)
        {
            if (File.Exists(logPath) && File.ReadAllText(logPath).Contains("menu-opened"))
                found = true;
            else
                Thread.Sleep(200);
        }
        Assert.True(found, $"InputProbe 未记录 menu-opened（日志：{logPath}）");
    }

    /// <summary>
    /// #693 二分·对照组：**主菜单形状**——菜单挂在按钮自身（<c>btn.ContextMenu</c>）且由该按钮打开。
    /// 真机探针实测这条链路完整（mousedown/mouseup/click 三层全有）。
    /// </summary>
    [Fact]
    public void 菜单挂按钮自身_项点击应触发_Click()
    {
        Assert.True(ClickMenuItem(MenuMountShape.ButtonOwnsMenu, out var diag),
            "主菜单形状的项点击没触发——输入栈/WPF 弹出层异常，与 #693 的应用侧结论矛盾：" + diag);
    }

    /// <summary>
    /// #693 二分·实验组：**卡片菜单形状**（<c>ModuleControl</c> 同构）——菜单挂在外层
    /// <c>_rootBorder.ContextMenu</c>，却由内部 <c>_menuBtn</c> 打开并把 PlacementTarget 指向按钮。
    /// 这是卡片菜单与主菜单**仅存**的结构差异（编辑模式的 MouseEnter/Leave 收起只在 IsEditMode 分支，
    /// 非编辑态不生效，已排除）。本用例红而对照组绿 ⇒ #693 根因即此挂载形状。
    /// </summary>
    [Fact]
    public void 菜单挂容器却由内部按钮打开_项点击应触发_Click()
    {
        Assert.True(ClickMenuItem(MenuMountShape.BorderOwnsMenuOpenedFromButton, out var diag),
            "卡片菜单形状（容器持有、按钮打开）项点击没触发——#693 根因即此挂载形状：" + diag);
    }

    /// <summary>
    /// #693 二分·实验组二：**带应用真实主题样式**的菜单（自定义 ContextMenu 模板 +
    /// MenuItem 的 emoji HeaderTemplate）——进程内前两条用例用的是 WPF 默认模板，
    /// 这是同模板/同窗假设下**仅剩**未测的结构差异。若本条红，根因在主题模板/emoji 头模
    /// （命中测试被自绘子树吃掉），与挂载形状无关。
    /// </summary>
    [Fact]
    public void 菜单套用应用真实主题样式_项点击应触发_Click()
    {
        Assert.True(ClickMenuItem(MenuMountShape.ButtonOwnsMenu, out var diag, loadAppTheme: true),
            "套用应用真实主题样式后项点击没触发——#693 根因在主题 ContextMenu 模板或 emoji HeaderTemplate：" + diag);
    }

    /// <summary>两种挂载形状（用例意图读名字即懂）。</summary>
    private enum MenuMountShape { ButtonOwnsMenu, BorderOwnsMenuOpenedFromButton }

    /// <summary>
    /// 两种挂载形状共用的点击流程：建窗 → 开菜单 → 取屏幕坐标 → 真鼠标点击 → 等 Click。
    /// 返回是否触发，并带出诊断（菜单项是否收到按下/抬起）。
    /// </summary>
    private bool ClickMenuItem(MenuMountShape shape, out string diag, bool loadAppTheme = false)
    {
        diag = "";
        var clicked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new ManualResetEventSlim(false);
        MenuItem? item = null;
        Dispatcher? pump = null;
        var seen = new System.Collections.Generic.List<string>();

        // 套用应用真实主题样式（转换器→控件→样式，与 App.xaml 同序）。
        // ⚠️ 两处纪律：不 new Application()（集成档共享 AppDomain，已建过即抛并炸主机）；
        // 且**在测试主线程加载**——后台线程里 XAML 解析异常是未处理异常，会直接崩掉测试主机。
        ResourceDictionary? theme = null;
        if (loadAppTheme)
        {
            theme = new ResourceDictionary();
            foreach (var d in new[] { "Converters", "Controls", "Styles" })
                theme.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/SideDesk;component/Themes/{d}.xaml"),
                });
        }

        var thread = new Thread(() =>
        {

            var window = new Window
            {
                Left = 40, Top = 80, Width = 260, Height = 160,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Title = "menu-mount-" + shape,
            };
            var border = new Border { Padding = new Thickness(8) };
            var button = new Button { Content = "open-menu", Width = 120, Height = 30 };
            border.Child = button;
            window.Content = border;

            item = new MenuItem { Header = "probe-item" };
            item.Click += (_, _) => clicked.TrySetResult("clicked");
            item.PreviewMouseDown += (_, _) => seen.Add("down");
            item.PreviewMouseUp += (_, _) => seen.Add("up");

            var menu = new ContextMenu();
            if (theme != null)
            {
                // ContextMenu 的隐式样式（自带圆角/阴影/滚动模板）；其 Style.Resources 里还有
                // MenuItem/分隔线样式，显式一并挂上——保证走的是应用真实模板，而非默认模板
                menu.Style = (Style)theme[typeof(ContextMenu)];
                if (menu.Style.Resources.Contains(typeof(MenuItem)))
                    item.Style = (Style)menu.Style.Resources[typeof(MenuItem)];
            }
            menu.Items.Add(item);

            // 形状差异只此一处：菜单归谁持有
            if (shape == MenuMountShape.ButtonOwnsMenu) button.ContextMenu = menu;
            else border.ContextMenu = menu;

            window.Show();
            // 两种形状都由内部按钮打开、放置目标指向按钮（产品 ModuleControl 的做法）
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;

            pump = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(ready.Wait(10000), "泵线程未就绪");

        Point screen = default;
        var laidOut = PumpUntil(() =>
        {
            pump!.Invoke(() =>
            {
                if (item!.IsLoaded && item.ActualWidth > 0)
                    screen = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
            }, DispatcherPriority.Background);
            return screen.X > 0;
        }, 10000);

        if (!laidOut) diag = "菜单项未布局（菜单没开出来？）";
        else
        {
            MouseInjector.Click((int)screen.X, (int)screen.Y);
            if (!clicked.Task.Wait(8000))
                diag = $"点击未触发 Click；菜单项收到: [{string.Join(",", seen)}]" +
                       "（有 down/up 无 click = 抬起路由断；两者皆无 = 按下就没进菜单）";
        }

        pump!.Invoke(() => Dispatcher.CurrentDispatcher.InvokeShutdown(), DispatcherPriority.Send);
        thread.Join(3000);
        return diag.Length == 0;
    }

    /// <summary>在泵线程的派发器上轮询条件（与 ModuleUiChainTests 同款思路，只是条件跑在对侧）。</summary>
    private static bool PumpUntil(Func<bool> condition, int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (condition()) return true;
            Thread.Sleep(30);
        }
        return condition();
    }
}
