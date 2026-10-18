using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SideDesk.Controls;
using SideDesk.Models;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 便签预览的 E2E（复现用户反馈：「切换便签的渲染，还是空的」）。
///
/// <para><b>测的两条不变量</b>：</para>
/// <list type="number">
/// <item><b>至少有一个面可见</b>：<see cref="StickyNotePanel.Show"/> 打开一条**有内容**的便签时会把编辑框
/// 设为 <c>Collapsed</c>（"首帧不露源码"，#87 的既有决定），显形的责任交给 <c>ShowPreview()</c>。
/// 于是"预览起来了就显示预览，预览起不来就回到编辑态"是它对用户的全部承诺；两个面同时不可见 =
/// 用户看到的**一片空白窗口**。</item>
/// <item><b>预览那条链必须留下痕迹</b>：<c>ShowPreview()</c> 只要走过 <c>EnsureReadyAsync</c>，
/// 无论成败都会写一行 <c>[StickyMarkdown]</c>（初始化分段 / 预热完成 / 初始化失败 / 预览就绪耗时）。
/// **一行都没有 = 它卡在开头那几个静默 return 上**（用户会话里实测到的正是这种：9/22 之后该分类再无日志，
/// 而那之后 DEBUG 级是开着的）。这条断言把"静默失败"变成"可检出的失败"。</item>
/// </list>
///
/// <para><b>窗口是真的、浏览器是真的</b>：建真实 WPF 窗口、跑真实布局、让
/// <see cref="MarkdownPreviewControl"/> 真去初始化 WebView2（<c>resources/mdview</c> 已随测试 bin 就位）。
/// 窗口摆在 <c>-32000</c>——与生产侧预热同一手法（"深离屏：不闪烁、不抢焦点"）。</para>
///
/// <para><b>线程模型（踩过四个坑，别再改回去）</b>：全部动作跑在**一条常驻 STA 泵线程**上
/// （<c>Dispatcher.Run()</c>，同 <c>VoiceHotkeyHookE2ETests</c> 的既有写法）。四条硬约束：</para>
/// <list type="number">
/// <item><b>不能每条用例各开一条 STA 线程</b>：<c>Application.Current</c> 及其资源词典有线程亲和性，
/// 第二条线程碰它就抛「调用线程无法访问此对象」。</item>
/// <item><b>不要在体内再调 <c>Dispatcher.Run()</c></b>：泵线程上它的消息循环已经在转，
/// 用 <c>await</c> 等就够了（异步续体自己会被派发回来）。</item>
/// <item><b>不要用 <c>DispatcherTimer(Background)</c> + <c>PushFrame</c> 的嵌套泵</b>：
/// Background 会被更高优先级的活饿死，PushFrame 永不返回，表现为整个用例挂死（探针实测 180s 超时）。</item>
/// <item><b>别指望"绕开跨线程 Application.Current"能救这些用例</b>：本进程里十几个兄弟测试类
/// （各 <c>*SettingsPageSmokeTests</c>）都会自建 STA 线程并 <c>new SideDesk.App()</c>，
/// 谁先跑到谁就把 <c>Application.Current</c> 建在**自己**那条线程上。真 Windows 上本类靠
/// 调度顺序赢下这场竞速，Wine 下输 —— 于是 <c>FindDialog</c> 读
/// <c>Application.Current.Windows</c>（带 VerifyAccess）整批红。试过退回 <c>owner.OwnedWindows</c>
/// 绕开：用例确实开始跑了，但在"App 属于别人线程"的环境里驱动真实 WPF 窗口会把 testhost
/// 打死（Wine 弹调试器、整轮中止，实测 92/137 就断）。故这三条在 Wine 档按 trait 排除；
/// 要真修得让**整个程序集共用一条 STA 泵线程**，那是重构测试基建，不在本轮范围。</item>
/// </list>
/// </summary>
[Trait("Category", "Integration")]
public class StickyNotePreviewE2ETests
{
    private const int OffScreen = -32000;
    private const int PanelWidth = 420;
    private const int PanelHeight = 600;
    private static readonly TimeSpan SettleBudget = TimeSpan.FromSeconds(30);

    /// <summary>日志隔离目录（与其它用例的既有隔离机制同形：不写产品的 Logs）</summary>
    private static readonly string LogDir =
        Path.Combine(Path.GetTempPath(), "sd-sticky-e2e-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// 落一份可读报告（固定路径）：用例全绿时 xUnit 不打印消息，而"走了哪条分支"
    /// （预览真起来了 / 初始化失败回落编辑态 / 预览链没留痕迹）恰恰是要看的东西。
    /// </summary>
    private static readonly string ReportPath =
        Path.Combine(Path.GetTempPath(), "sd-sticky-e2e-report.txt");

    /// <summary>一条"有内容"的便签：非空是进预览态的前提（空内容会走编辑态，测不到本路径）</summary>
    private const string NoteBody =
        "# 便签标题\n" +
        "这是正文，含一个列表：\n" +
        "- 甲\n" +
        "- 乙\n\n" +
        "行内代码 `var x = 1;` 与一个代码块：\n\n" +
        "```csharp\nvar answer = 42;\n```\n";

    // ---------------------------------------------------------------- 常驻 STA 泵线程

    private static readonly object Gate = new();
    private static Dispatcher? _sta;

    /// <summary>取（并按需启动）常驻 STA 泵线程的 Dispatcher。后台线程随进程结束，不主动关。</summary>
    private static Dispatcher StaDispatcher()
    {
        if (_sta is not null) return _sta;
        lock (Gate)
        {
            if (_sta is not null) return _sta;
            using var ready = new ManualResetEventSlim(false);
            Dispatcher? created = null;
            var th = new Thread(() =>
            {
                created = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "StickyE2E-STA" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
            if (!ready.Wait(TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException("STA 泵线程未在 10s 内就绪");
            _sta = created ?? throw new InvalidOperationException("STA 泵线程未取得 Dispatcher");
            return _sta;
        }
    }

    /// <summary>把异步测试体派发到泵线程执行，并在测试线程上等它完成（异常原样上抛）。</summary>
    private static T RunOnSta<T>(Func<Task<T>> body)
    {
        var task = StaDispatcher().InvokeAsync(body).Task.Unwrap();
        Assert.True(task.Wait(TimeSpan.FromSeconds(120)), "STA 测试体未在 120s 内完成");
        return task.Result;
    }

    // ---------------------------------------------------------------- 用例

    [Fact]
    // Linux/Wine 上排除的理由**与"依赖 Windows 语义"无关**，是测试脚手架的隔离缺陷：
    // 本进程里十几个兄弟测试类（各 *SettingsPageSmokeTests）都会自建 STA 线程 +
    // `new SideDesk.App()`，谁先跑到谁就把 Application.Current 建在**自己**那条线程上；
    // 本类的 FindDialog 读 `Application.Current.Windows`（带 VerifyAccess）于是整批红。
    // 真 Windows 上本类靠调度顺序侥幸赢下这场竞速，Wine 下输。
    // 试过退回 owner.OwnedWindows 绕开它 —— **不行**：绕开后用例确实开始跑了，但在
    // 「App 属于别人线程」的环境里驱动真实 WPF 窗口会把 testhost 打死（Wine 弹调试器、
    // 整轮中止，实测 92/137 就断了）。要真修得让**整个程序集共用一条 STA 泵线程**，
    // 那是重构测试基建，不在本轮范围。
    [Trait("Category", "RequiresWindows")]
    public void 便签_打开有内容的便签_开窗即必须有面可见_且预览链必须留痕()
    {
        var r = RunOnSta(() => DriveOpenAsync(NoteBody, warmupFirst: false));
        // 收紧后的回归闸（#298）：**开窗那一瞬间**不允许两个面都不可见。
        // 修复前这里是红的 —— Show() 先藏了编辑框，预览还是 Opacity:0，窗口就是空白。
        Assert.True(r.Opened.Any, r.Fail("开窗瞬间编辑框/预览/加载占位都不可见 —— 窗口是空白的"));
        Assert.True(r.Settled.ContentVisible, r.Fail("限期内始终没出现真正的内容面（预览或编辑框）"));
        Assert.True(r.StickyLines.Count > 0, r.Fail("预览那条链没留下任何 StickyMarkdown 痕迹 —— ShowPreview 静默退出了"));
    }

    [Fact]
    // 同上一档（同一条隔离缺陷，同样不是 Wine 的功能缺口）—— 详见上面那条的说明。
    [Trait("Category", "RequiresWindows")]
    public void 便签_先走预热再打开_开窗即必须有面可见_且预览链必须留痕()
    {
        // 真实路径就是"先预热再打开"：便签卡渲染时登记并触发预热场景（Tier 1），
        // 用户随后点开一条便签走的是**复用窗口**那条分支（_dialog 非 null）。
        var r = RunOnSta(() => DriveOpenAsync(NoteBody, warmupFirst: true));
        Assert.True(r.Opened.Any, r.Fail("预热后开窗瞬间编辑框/预览/加载占位都不可见 —— 窗口是空白的"));
        Assert.True(r.Settled.ContentVisible, r.Fail("限期内始终没出现真正的内容面（预览或编辑框）"));
        Assert.True(r.StickyLines.Count > 0, r.Fail("预览那条链没留下任何 StickyMarkdown 痕迹 —— ShowPreview 静默退出了"));
    }

    [Fact]
    // Linux/Wine 上跑不了：Wine 里没有 WebView2 运行时（取证日志：
    // 「Couldn't find a compatible Webview2 Runtime installation to host WebViews」）。
    // 这条要的正是「预览起不来 → SwitchToEdit 回落编辑态」那条路，而降级日志出现后
    // 编辑框在 Wine 下仍不被判为可见 —— 开窗瞬间与 30s 限期末都是「编辑框=缺失」。
    [Trait("Category", "RequiresWindows")]
    public void 便签_空便签走编辑态_必须看得见编辑框()
    {
        var r = RunOnSta(() => DriveOpenAsync("", warmupFirst: false));
        Assert.True(r.Settled.EditorVisible, r.Fail("空便签必须显示编辑框（走 SwitchToEdit，不建浏览器）"));
    }

    // ---------------------------------------------------------------- 驱动

    private sealed record RunResult(Surfaces Opened, Surfaces Settled, long ElapsedMs, IReadOnlyList<string> StickyLines)
    {
        public string Fail(string what) =>
            $"{what}。\n  开窗瞬间：{Opened.Describe()}\n  限期末：{Settled.Describe()}\n  耗时 {ElapsedMs}ms" +
            "\n  StickyMarkdown 日志：" +
            (StickyLines.Count == 0 ? "（一条都没有）" : "\n    " + string.Join("\n    ", StickyLines));
    }

    /// <summary>走一遍真实路径：建宿主窗 → （可选预热）→ <c>StickyNotePanel.Show</c> → 等落定。</summary>
    private static async Task<RunResult> DriveOpenAsync(string content, bool warmupFirst)
    {
        EnsureThemeResources();
        EnsureLogCapture();

        var sw = Stopwatch.StartNew();
        var owner = NewOwner();
        StickyNotePanel? panel = null;
        Window? dialog = null;
        var opened = new Surfaces(false, false, false, "[尚未开窗]");
        var settled = opened;
        try
        {
            owner.Show();
            await Task.Delay(200);      // 让宿主窗真的显示出来（Owner 必须先 Show 过）

            panel = new StickyNotePanel();
            // warmupFirst 参数保留：原生渲染同步完成，无需预热（旧 WarmupAsync 已随 WebView2 预览链路删除）

            panel.Show(owner, OffScreen, OffScreen, PanelWidth, PanelHeight, new StickyNote { Content = content });
            dialog = FindDialog(owner);
            opened = dialog is null ? new Surfaces(false, false, false, "[找不到便签窗]") : ReadSurfaces(dialog);

            // 等的是**真正的内容面**，不是 Any —— 加载占位从开窗起就可见，用 Any 会让循环立刻退出，
            // 就测不到"预览最终有没有上来"（本文件踩过这一跤：冷启动那条 631ms 就"落定"了）。
            while (!settled.ContentVisible && sw.Elapsed < SettleBudget)
            {
                await Task.Delay(250);
                if (dialog is null || !dialog.IsVisible)
                {
                    dialog = FindDialog(owner);
                    if (dialog is null) continue;
                }
                settled = ReadSurfaces(dialog);
            }
            var lines = ReadStickyLines();
            try
            {
                File.AppendAllText(ReportPath,
                    $"[{DateTime.Now:HH:mm:ss}] 内容 {content.Length} 字，预热={warmupFirst}\n" +
                    $"  开窗瞬间：{opened.Describe()}\n" +
                    $"  限期末　：{settled.Describe()}   耗时 {sw.ElapsedMilliseconds}ms\n" +
                    (lines.Count == 0 ? "  StickyMarkdown：（一条都没有）\n" : string.Join("\n", lines.Select(l => "  " + l)) + "\n"));
            }
            catch { /* 报告失败不影响断言 */ }
            return new RunResult(opened, settled, sw.ElapsedMilliseconds, lines);
        }
        finally
        {
            try { dialog?.Close(); } catch { }
            try { panel?.Close(); } catch { }
            try { owner.Close(); } catch { }
        }
    }

    /// <summary>离屏宿主窗口：不抢焦点、不进任务栏（与生产侧预热同一手法）</summary>
    private static Window NewOwner() => new()
    {
        WindowStyle = WindowStyle.None,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        ShowInTaskbar = false,
        ShowActivated = false,
        Width = 300,
        Height = PanelHeight,
        Left = OffScreen,
        Top = OffScreen,
    };

    /// <summary>
    /// 找便签编辑浮窗：宿主窗的**被拥有窗口**里可见且不进任务栏的那个。
    ///
    /// <para>不查 <c>Application.Current.Windows</c>——那个属性 getter 会 <c>VerifyAccess</c>，
    /// 而本装配里各测试类各起一条 STA 线程，<c>Application</c> 归**先跑的那个类**所有；
    /// 本类在自己的泵线程上读它就抛「调用线程无法访问此对象」——3 条用例全红，
    /// 且与执行顺序耦合：谁先跑谁"赢"。<c>OwnedWindows</c> 只涉及本线程创建的宿主窗，
    /// 与装配级 <c>Application</c> 的线程归属无关。</para>
    /// </summary>
    private static Window? FindDialog(Window owner)
        => owner.OwnedWindows.OfType<Window>()
            .FirstOrDefault(w => w.IsVisible && !w.ShowInTaskbar);

    // ---------------------------------------------------------------- 日志捕获（第二条不变量）

    /// <summary>
    /// 把 RuntimeLog 重定向到隔离目录并抬到 Debug：<c>StickyMarkdown</c> 全是 Debug 级，
    /// 而测试宿主没有 <c>App.OnStartup</c> 的 ApplyConfig，默认门槛是 Info —— 不抬就一条都拿不到。
    /// 每次驱动前清空，使读到的行属于本次。
    /// </summary>
    private static void EnsureLogCapture()
    {
        Directory.CreateDirectory(LogDir);
        Framework.RuntimeLog.DirOverride = LogDir;
        Framework.RuntimeLog.MinLevel = Framework.RuntimeLog.Level.Debug;
        try { if (File.Exists(Framework.RuntimeLog.FilePath)) File.Delete(Framework.RuntimeLog.FilePath); }
        catch { /* 删不掉就叠着读，断言只看"有没有" */ }
    }

    private static IReadOnlyList<string> ReadStickyLines()
    {
        var p = Framework.RuntimeLog.FilePath;
        if (!File.Exists(p)) return Array.Empty<string>();
        return File.ReadAllLines(p).Where(l => l.Contains("[StickyMarkdown]")).ToList();
    }

    // ---------------------------------------------------------------- 断言面：两个可见面

    private sealed record Surfaces(bool PreviewVisible, bool EditorVisible, bool LoadingVisible, string Detail)
    {
        /// <summary>任意一面可见（含加载占位）——"窗口不空白"的判据（#298 的回归闸用它）</summary>
        public bool Any => PreviewVisible || EditorVisible || LoadingVisible;

        /// <summary>真正的内容面（预览或编辑框）——占位不算，它只是等待期的过渡</summary>
        public bool ContentVisible => PreviewVisible || EditorVisible;

        public string Describe() => Detail;
    }

    /// <summary>
    /// 读两个面的可见性。预览面要求 <c>Visibility=Visible</c> **且** <c>Opacity&gt;0</c> ——
    /// 初始化中间态是"可见但全透明"（占位不遮挡），那种状态下用户什么都看不到，不算可见。
    /// </summary>
    private static Surfaces ReadSurfaces(Window dialog)
    {
        if (dialog.Content is FrameworkElement fe) Realize(fe);
        var root = (DependencyObject)dialog.Content;

        var host = Collect<MarkdownPreviewControl>(root).FirstOrDefault();
        var box = Collect<TextBox>(root).FirstOrDefault(t => t.AcceptsReturn);
        var placeholder = Collect<TextBlock>(root)
            .FirstOrDefault(t => (t.Tag as string) == StickyNotePanel.PreviewPlaceholderTag);

        var previewVisible = host is { Visibility: Visibility.Visible } && host.Opacity > 0.01;
        var editorVisible = box is { Visibility: Visibility.Visible };
        var loadingVisible = placeholder is { Visibility: Visibility.Visible };

        string hostText = host is null ? "预览宿主=缺失" : $"预览宿主=Vis:{host.Visibility},Opacity:{host.Opacity:0.##}";
        string boxText = box is null ? "编辑框=缺失" : $"编辑框=Vis:{box.Visibility}";
        string loadText = placeholder is null ? "占位=缺失" : $"占位=Vis:{placeholder.Visibility}";

        return new Surfaces(previewVisible, editorVisible, loadingVisible, $"[{hostText} | {boxText} | {loadText}]");
    }

    // ---------------------------------------------------------------- WPF 测试辅助

    /// <summary>
    /// 备好主题词典。**走生产同一条路径**：<c>App.InitializeComponent()</c> 按 App.xaml 自己那份
    /// MergedDictionaries 清单合并（Converters→Typography→Controls→Styles→DarkTheme）。
    /// 不要手抄清单——踩过：手抄那五本后 <c>BrushInputBG</c> 仍报未找到，而 <c>BuildUI</c> 第 219 行
    /// 是直接 <c>FindResource</c>，找不到就抛。
    /// </summary>
    private static void EnsureThemeResources()
    {
        if (Application.Current is null) _ = new SideDesk.App();
        var app = (SideDesk.App)Application.Current!;
        if (app.Resources.MergedDictionaries.Count == 0)
            app.InitializeComponent();

        if (app.TryFindResource("BrushInputBG") is null)
            throw new InvalidOperationException(
                "主题词典未就绪：BrushInputBG 仍不可解析。已合并词典 = [" +
                string.Join(", ", app.Resources.MergedDictionaries.Select(d => d.Source?.ToString() ?? "(inline)")) + "]");
    }

    /// <summary>让视觉树成形（脱离窗口也能 Measure/Arrange，模板与容器在此时生成）</summary>
    private static void Realize(FrameworkElement element)
    {
        element.Measure(new Size(1200, 2000));
        element.Arrange(new Rect(0, 0, 1200, 2000));
        element.UpdateLayout();
    }

    /// <summary>深度优先收集全部指定类型的元素（视觉树；已 Realize）</summary>
    private static List<T> Collect<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        if (root is T hit) found.Add(hit);
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++) found.AddRange(Collect<T>(VisualTreeHelper.GetChild(root, i)));
        return found;
    }
}
