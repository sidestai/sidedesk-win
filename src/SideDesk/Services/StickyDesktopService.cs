using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 便签「钉选到桌面」的悬浮窗服务（issue #300）：把某条便签以黄色便签样式常驻屏幕（topmost），
/// 可直接在窗内编辑，改动同步回便签数据；取消钉选即关闭。
///
/// <para><b>为什么放 Services 而非 Controls</b>：本服务创建并托管若干独立顶层窗口（不属于侧栏可视树），
/// 是「跨侧栏的桌面级窗口管理」职责，与 <c>WebShareService</c>/<c>ClipboardService</c> 同层。窗口以
/// <c>new Window{}</c> 实例构建（非 <c>Window</c> 子类），外观全部经主题资源键 <c>SetResourceReference</c>
/// 取用，不写死颜色/字号/圆角字面量（皮肤耦合门禁）。</para>
///
/// <para><b>幂等</b>：以 <c>note.Id</c> 为键。<see cref="Open"/> 对已开的便签只刷新回调与内容，不重复建窗——
/// 于是宿主每次 <c>RenderPanels</c>（含启动恢复）都可无脑对所有钉选便签调用 <see cref="Open"/>。</para>
/// </summary>
public static partial class StickyDesktopService
{
    private const double DefaultW = 240;
    private const double DefaultH = 240;
    private const double MinSize = 40;      // 小于此值视为「尚未调整过尺寸」
    private const int SaveDebounceMs = 600; // 输入/拖动/缩放停止后多久落盘

    private sealed class Entry
    {
        public Window Window = null!;
        public Controls.RichNoteEditor Editor = null!;
        public StickyNote Note = null!;
        public string LastContent = "";              // 最近一次加载/保存的 Markdown，Open 刷新时据此判是否需重载
        public Action Persist = static () => { };   // 写盘（ConfigManager.Save）
        public Action Unpinned = static () => { };  // 用户关窗 → 通知宿主取消钉选
        public DispatcherTimer? SaveTimer;
        public bool SuppressText;                    // 程序回填文本时抑制 TextChanged（防误标脏）
        public TextBlock? Title;                     // 顶栏左侧实时标题（取正文第一行）
        public bool UserClosed;                      // 用户主动关窗（✕ / Alt+F4）置 true；应用退出的批量关窗保持 false → win.Closed 据此决定是否通知宿主记 DeskClosed（#490 后续）
    }

    private static readonly Dictionary<string, Entry> _open = new();
    private static int _cascade;   // 新窗级联偏移计数（避免多张便签完全重叠）

    /// <summary>该便签的桌面悬浮窗是否已打开。</summary>
    public static bool IsOpen(string noteId) => _open.ContainsKey(noteId);

    /// <summary>当前获得焦点的桌面便签悬浮窗对应的便签 Id（无焦点便签窗时为 null）。侧栏据此给对应行画「选中/焦点」圈（#480）。</summary>
    public static string? ActiveNoteId { get; private set; }

    /// <summary>当前焦点便签窗切换（获得/失去焦点、开/关）时触发；供侧栏便签行刷新选中圈（在 UI 线程）。</summary>
    public static event Action? ActiveChanged;

    /// <summary>把某便签的桌面悬浮窗激活到前台（用户从侧栏点开时用，使其成为「当前焦点便签」）。</summary>
    public static void Activate(string noteId)
    {
        if (_open.TryGetValue(noteId, out var e)) { try { e.Window.Activate(); } catch { } }   // 静默: 激活失败不影响打开主流程，用户仍可手动点窗
    }

    // 记录当前焦点便签，变化时通知侧栏刷新选中圈（在 UI 线程调用）
    private static void SetActive(string? id)
    {
        if (ActiveNoteId == id) return;
        ActiveNoteId = id;
        try { ActiveChanged?.Invoke(); } catch { }   // 静默: 侧栏选中圈刷新失败不影响窗口主流程
    }

    /// <summary>某便签侧栏行高亮态变化时触发（noteId, 是否高亮）；高亮＝「已钉选 且 桌面窗显示中」，非钉选的 peek 弹窗永不高亮（在 UI 线程，#490 后续）。</summary>
    public static event Action<string, bool>? HighlightChanged;

    // 通知侧栏刷新高亮背景（在 UI 线程调用；节点局部重绘，不走整卡重绘）
    private static void NotifyHighlight(string id, bool highlight)
    {
        try { HighlightChanged?.Invoke(id, highlight); } catch { }   // 静默: 侧栏高亮刷新失败不影响窗口主流程
    }

    /// <summary>
    /// 打开（或刷新）某条便签的桌面悬浮窗。幂等：已开则更新回调并同步内容，不重建窗口。
    /// </summary>
    /// <param name="note">目标便签（其 <see cref="StickyNote.Pinned"/>/几何字段由本服务读写）</param>
    /// <param name="persist">落盘回调（内容/几何变化后调用，宿主负责 ConfigManager.Save）</param>
    /// <param name="unpinned">用户在窗内点 ✕ 关窗时回调（宿主据此把 Pinned 置回 false 并刷新卡片）</param>
    /// <param name="activate">是否把该窗激活到前台成为「当前焦点便签」（用户从侧栏点开为 true；启动恢复批量重放为 false，不抢焦点）</param>
    public static void Open(StickyNote note, Action persist, Action unpinned, Window? owner = null, bool activate = false)
    {
        if (note == null) return;
        if (_open.TryGetValue(note.Id, out var exist))
        {
            exist.Persist = persist ?? exist.Persist;
            exist.Unpinned = unpinned ?? exist.Unpinned;
            exist.Note = note;
            // 内容可能在别处（编辑浮窗）被改：同步到已开的桌面窗（RichNoteEditor.Load 内部抑制 TextChanged，不脏标记）
            var content = note.Content ?? "";
            if (content != exist.LastContent)
            {
                exist.SuppressText = true;
                exist.Editor.Load(content, note.Id);
                exist.LastContent = content;
                exist.SuppressText = false;
                UpdateTitle(exist);          // 内容在他处被改 → 同步刷新顶栏标题
            }
            if (activate) Activate(note.Id);   // 已开着也把它带到前台，成为当前焦点便签
            return;
        }
        Build(note, persist, unpinned, owner);
        NotifyHighlight(note.Id, note.Pinned);   // 新窗口已显示 → 高亮＝钉选态（非钉选的 peek 弹窗不点亮侧栏，#490 后续）
        if (activate) Activate(note.Id);
    }

    /// <summary>静默关闭某便签的桌面悬浮窗（宿主主动取消钉选时用；不回调 <c>unpinned</c>，状态由宿主自己维护）。</summary>
    public static void Close(string noteId)
    {
        if (!_open.TryGetValue(noteId, out var e)) return;
        e.SaveTimer?.Stop();
        _open.Remove(noteId);          // 先摘除：Closed 回调据此判定为「静默关闭」，不再回通知宿主
        if (ActiveNoteId == noteId) SetActive(null);   // 关窗即失去焦点：清当前焦点便签（侧栏撤选中圈）
        NotifyHighlight(noteId, false);   // 窗口已隐藏 → 侧栏撤掉该行高亮
        try { e.Window.Close(); } catch { }
    }

    /// <summary>关闭全部桌面悬浮窗（退出兜底用；应用关停时 WPF 也会关闭这些顶层窗口）。</summary>
    public static void CloseAll()
    {
        foreach (var id in new List<string>(_open.Keys)) Close(id);
    }

    // ------------------------------------------------------------------
    // 构建
    // ------------------------------------------------------------------
    private static void Build(StickyNote note, Action persist, Action unpinned, Window? owner = null)
    {
        var id = note.Id;
        var geo = ResolveGeometry(note, ScreenGeometry.WorkAreaOf(owner), _cascade++);   // owner 所在屏工作区（#464），不再绑主屏

        var win = new Window
        {
            Title = Framework.Lang.T("common.stickyNotes"),
            Width = geo.W,
            Height = geo.H,
            Left = geo.Left,
            Top = geo.Top,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,     // 无标题栏 → 无最大化/最小化按钮
            ResizeMode = ResizeMode.CanResize,  // 可调整尺寸（边缘拖拽由 WindowChrome 提供）
            Topmost = note.Pinned,              // 置顶＝钉选：钉选常驻置顶；取消钉选（peek）为普通窗口，点别窗即落到后面
            ShowInTaskbar = false,
            ShowActivated = false,              // 不抢焦点（启动恢复多张时尤其重要）
            // 必须与 Background=Transparent 成对：非分层窗口上的“透明”会被画成黑色，
            // 而内容 Border 是圆角 → 四角各露出一小块黑像素（同 StickyNotePanel / DeskNotePanel 的做法）
            AllowsTransparency = true,
            Background = Brushes.Transparent,
        };
        // CaptionHeight=0：拖动由自绘顶栏接管；ResizeBorderThickness=0：关掉原生边缘缩放，
        // 改由自绘 8 向手柄处理（原生缩放循环不透明，无法在缩放途中插入磁吸，见 .Snap 分片）
        WindowChrome.SetWindowChrome(win, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(),  // 直角（不写字面量数字，避开皮肤耦合门禁）
        });

        var root = new Border { BorderThickness = new Thickness(1) };   // 边框很窄
        root.SetResourceReference(Border.BackgroundProperty, "BrushStickyNoteBG");
        root.SetResourceReference(Border.BorderBrushProperty, "BrushStickyNoteBorder");
        root.CornerRadius = ThemeTokens.Radius(4);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                 // 顶栏（拖动 + ✕）
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 编辑区

        // === 编辑区：原生富文本（Markdown ⇄ FlowDocument 所见即所得），改动同步回便签数据 ===
        var editor = new Controls.RichNoteEditor("BrushStickyNoteText", null, "BrushStickyNoteFieldBG", "BrushStickyNoteBorder");
        editor.Load(note.Content, note.Id);
        Grid.SetRow(editor, 1);

        // === 顶栏：可拖动；右侧从右到左 ✕ / 图钉 / 工具 / 搜索 ===
        var topBar = new Grid { Height = 24, Background = Brushes.Transparent };
        topBar.MouseLeftButtonDown += (_, e) =>
        {
            if (IsWithinButton(e.OriginalSource as DependencyObject)) return;   // 点在按钮上不拖动
            if (e.LeftButton == MouseButtonState.Pressed) BeginDrag(win, topBar, e, id);   // 自绘拖动：支持实时磁吸对齐（见 .Snap 分片）
        };
        // === 顶栏左侧：实时标题（取正文第一行；随编辑更新，右侧留白避开按钮组）===
        var titleText = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 108, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = Framework.AppSettings.Instance.FS(12),
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "BrushStickyNoteText");
        topBar.Children.Add(titleText);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        var searchBtn = BuildIconButton("search", Framework.Lang.T("common.search"), (_, _) => editor.SearchVisible = !editor.SearchVisible);
        var toolsBtn = BuildIconButton("tools", Framework.Lang.T("common.tools"), (_, _) => editor.ToolbarVisible = !editor.ToolbarVisible);
        Button pinBtn = null!;   // 先声明再赋值：初始化 lambda 需引用自身切换视觉（CS0841 规避）
        pinBtn = BuildIconButton("pin", Framework.Lang.T(note.Pinned ? "common.unpin" : "common.pin"), (_, _) =>
        {
            note.Pinned = !note.Pinned;                 // 图钉＝切换钉选态（#482/#486）：落盘 + 决定重启恢复；不改窗口显隐
            win.Topmost = note.Pinned;                  // 置顶跟随钉选：取消钉选后降为普通窗口，点别窗即落到后面（不再常驻置顶）
            UpdatePinVisual(pinBtn, note.Pinned);
            NotifyHighlight(id, note.Pinned);           // 窗显示中 → 高亮＝钉选态：钉上点亮侧栏、取消即撤（#490 后续）
            try { persist?.Invoke(); } catch { }        // 静默: 落盘失败不打断交互，下次编辑/关窗会重试
        });
        UpdatePinVisual(pinBtn, note.Pinned);
        var closeBtn = BuildCloseButton();
        closeBtn.Click += (_, _) => { if (_open.TryGetValue(id, out var ec)) ec.UserClosed = true; try { win.Close(); } catch { } };   // 用户点 ✕＝主动关窗：标记 UserClosed（Closed 回调据此记 DeskClosed）；应用退出批量关窗不走此处→不标记→不记，保留下次启动恢复
        buttons.Children.Add(searchBtn);
        buttons.Children.Add(toolsBtn);
        buttons.Children.Add(pinBtn);
        buttons.Children.Add(closeBtn);
        topBar.Children.Add(buttons);
        Grid.SetRow(topBar, 0);

        grid.Children.Add(topBar);
        grid.Children.Add(editor);
        root.Child = grid;
        win.Content = root;
        InstallResizeGrips(win, grid, id);   // 自绘 8 向缩放手柄（取代原生边缘缩放，以支持实时大小磁吸）

        var entry = new Entry { Window = win, Editor = editor, Note = note, LastContent = note.Content ?? "", Persist = persist ?? (() => { }), Unpinned = unpinned ?? (() => { }), Title = titleText };
        _open[id] = entry;
        UpdateTitle(entry);          // 初始标题

        editor.TextChanged += (_, _) =>
        {
            if (entry.SuppressText) return;
            entry.Note.Content = editor.GetMarkdown();   // 数据即时同步（Markdown 存储口径）
            entry.LastContent = entry.Note.Content;
            UpdateTitle(entry);                          // 正文改动 → 标题实时跟随
            ScheduleSave(entry);
        };
        win.PreviewKeyDown += (_, e) =>
        {
            // 全局 Ctrl+F：无论焦点在窗内何处都唤起搜索条
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.F)
            {
                editor.SearchVisible = true;
                e.Handled = true;
            }
            else if (e.Key == Key.System && e.SystemKey == Key.F4 && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            {
                entry.UserClosed = true;   // Alt+F4 也是用户主动关窗：等同 ✕（记 DeskClosed、不自动恢复），不拦截关闭本身
            }
        };
        win.LocationChanged += (_, _) => { entry.Note.PinLeft = win.Left; entry.Note.PinTop = win.Top; ScheduleSave(entry); };
        win.SizeChanged += (_, _) => { entry.Note.PinWidth = win.Width; entry.Note.PinHeight = win.Height; ScheduleSave(entry); };
        // 当前焦点便签（#480）：本窗获得焦点 → 记为活动便签（侧栏对应行画选中圈）；失去焦点 → 若正是它则清空
        win.Activated += (_, _) => SetActive(id);
        win.Deactivated += (_, _) => { if (ActiveNoteId == id) SetActive(null); };
        win.Closed += (_, _) =>
        {
            if (!_open.TryGetValue(id, out var e2)) return;   // 已被 Close() 静默摘除 → 宿主已知晓，不重复通知
            e2.SaveTimer?.Stop();
            _open.Remove(id);
            if (ActiveNoteId == id) SetActive(null);          // 用户点 ✕ / Alt+F4 关窗 → 清当前焦点便签
            NotifyHighlight(id, false);                       // 窗口已隐藏 → 侧栏撤掉该行高亮
            if (e2.UserClosed) { try { e2.Unpinned(); } catch { } }   // 仅用户主动关窗（✕/Alt+F4）才通知宿主记 DeskClosed（不改钉选态，#486）；应用退出的批量关窗不记 → 钉选且显示中的便签下次启动仍自动恢复（#490 后续）
        };

        try { win.Show(); } catch (Exception ex) { Framework.RuntimeLog.Debug("StickyDesktop", $"打开桌面便签失败: {ex.Message}"); }
    }

    /// <summary>顶栏图标按钮：透明底 + 矢量图标（覆为便签专用前景色，黄底对比），悬停微高亮；去系统按钮 chrome。</summary>
    private static Button BuildIconButton(string iconName, string tooltip, RoutedEventHandler onClick)
    {
        var icon = Controls.UiIcons.Create(iconName, 14);
        icon.SetResourceReference(System.Windows.Shapes.Path.FillProperty, "BrushStickyNoteText");   // 覆盖默认 text.main → 便签文字色
        var btn = new Button
        {
            Content = icon,
            Width = 22,
            Height = 20,
            Margin = new Thickness(0, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            ToolTip = tooltip,
        };
        var tpl = new ControlTemplate(typeof(Button));
        var borderF = new FrameworkElementFactory(typeof(Border));
        borderF.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderF.SetValue(Border.CornerRadiusProperty, ThemeTokens.Radius(4));
        var presenterF = new FrameworkElementFactory(typeof(ContentPresenter));
        presenterF.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenterF.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderF.AppendChild(presenterF);
        tpl.VisualTree = borderF;
        btn.Template = tpl;

        btn.Click += onClick;
        btn.MouseEnter += (_, _) => btn.SetResourceReference(Control.BackgroundProperty, "BrushStickyNoteBorder");
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        return btn;
    }

    /// <summary>刷新顶栏标题：取正文纯文本第一行（剥离 Markdown 块前缀与强调符号）；空则回退为「便签」。</summary>
    private static void UpdateTitle(Entry e)
    {
        if (e.Title == null) return;
        try { e.Title.Text = ExtractTitle(e.Editor.PlainText); } catch { }   // 静默: 标题刷新失败不影响编辑主流程，下次输入会重试
    }

    /// <summary>从纯文本提取标题：取第一行并清理常见 Markdown 语法标记（纯函数，可单测）。</summary>
    internal static string ExtractTitle(string? plain)
    {
        string fallback = Framework.Lang.T("common.stickyNotes");
        if (string.IsNullOrWhiteSpace(plain)) return fallback;

        // FlowDocument 段落分隔可能是 \r\n / \u2028 / \u2029，统一按第一行取
        var line = plain.Split(new[] { '\r', '\n', '\u2028', '\u2029' }, StringSplitOptions.None)[0].Trim();
        // 剥离块前缀：# 标题、> 引用、- * + 无序、1. / 1) 有序、[ ] / [x] 任务列表
        line = System.Text.RegularExpressions.Regex.Replace(line, @"^(#{1,6}\s*|>\s*|[-*+]\s+|\d+[.)]\s+|\[[ xX]\]\s*)", "");
        // 去掉首尾残留的强调符号（** * __ _ ~~）
        line = line.Trim().Trim('*', '_', '~').Trim();
        return string.IsNullOrWhiteSpace(line) ? fallback : line;
    }

    /// <summary>刷新图钉按钮视觉：已钉选＝实色，未钉选＝半透明；tooltip 随之切换（#482 图钉＝钉选开关）。</summary>
    private static void UpdatePinVisual(Button pinBtn, bool pinned)
    {
        if (pinBtn.Content is System.Windows.Shapes.Path icon) icon.Opacity = pinned ? 1.0 : 0.4;
        pinBtn.ToolTip = Framework.Lang.T(pinned ? "common.unpin" : "common.pin");
    }

    /// <summary>沿可视树上溯，判断事件源是否落在某个 Button 内（顶栏拖动时据此跳过按钮）。</summary>
    private static bool IsWithinButton(DependencyObject? src)
    {
        try
        {
            for (var d = src; d != null; d = VisualTreeHelper.GetParent(d))
                if (d is Button) return true;
        }
        catch { }
        return false;
    }

    /// <summary>顶栏 ✕ 按钮：去默认外观、悬停微高亮（走主题资源键，不写死颜色）。</summary>
    private static Button BuildCloseButton()
    {
        var btn = new Button
        {
            Content = "✕",
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            FontSize = Framework.AppSettings.Instance.FS(12),
            ToolTip = Framework.Lang.T("common.close"),
        };
        btn.SetResourceReference(Control.ForegroundProperty, "BrushStickyNoteText");

        // 自定义模板：Border(背景随 TemplateBinding) 承载居中内容，去掉系统按钮 chrome
        var tpl = new ControlTemplate(typeof(Button));
        var borderF = new FrameworkElementFactory(typeof(Border));
        borderF.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderF.SetValue(Border.CornerRadiusProperty, ThemeTokens.Radius(4));
        var presenterF = new FrameworkElementFactory(typeof(ContentPresenter));
        presenterF.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenterF.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderF.AppendChild(presenterF);
        tpl.VisualTree = borderF;
        btn.Template = tpl;

        btn.MouseEnter += (_, _) => btn.SetResourceReference(Control.BackgroundProperty, "BrushStickyNoteBorder");
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        return btn;
    }

    /// <summary>防抖落盘：输入/拖动/缩放停止 <see cref="SaveDebounceMs"/> 后写一次盘（避免拖动时高频全量保存）。</summary>
    private static void ScheduleSave(Entry e)
    {
        if (e.SaveTimer == null)
        {
            e.SaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SaveDebounceMs) };
            e.SaveTimer.Tick += (_, _) =>
            {
                e.SaveTimer?.Stop();
                try { e.Persist(); } catch { }
            };
        }
        e.SaveTimer.Stop();
        e.SaveTimer.Start();
    }

    /// <summary>
    /// 计算悬浮窗几何（纯函数，可单测）：已调整过尺寸则还原上次位置/尺寸（并夹进工作区），
    /// 否则用默认尺寸 + 级联位置（避免多张便签完全重叠）。
    /// </summary>
    internal static (double Left, double Top, double W, double H) ResolveGeometry(StickyNote note, Rect workArea, int cascadeIndex)
    {
        double w = note.PinWidth >= MinSize ? note.PinWidth : DefaultW;
        double h = note.PinHeight >= MinSize ? note.PinHeight : DefaultH;

        double left, top;
        if (note.PinWidth >= MinSize && note.PinHeight >= MinSize)
        {
            left = note.PinLeft;
            top = note.PinTop;
        }
        else
        {
            const int step = 28;
            int i = ((cascadeIndex % 8) + 8) % 8;
            left = workArea.Left + 80 + i * step;
            top = workArea.Top + 80 + i * step;
        }

        // 夹进工作区（还原到已拔掉的副屏、或级联溢出时兜底）
        if (left + w > workArea.Right) left = workArea.Right - w - 20;
        if (top + h > workArea.Bottom) top = workArea.Bottom - h - 20;
        if (left < workArea.Left) left = workArea.Left + 20;
        if (top < workArea.Top) top = workArea.Top + 20;
        return (left, top, w, h);
    }
}
