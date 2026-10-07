using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SideDesk.Services;
using SideDesk.UI.Yaml;

namespace SideDesk.Controls;

/// <summary>
/// 便签原生富文本编辑器（去 WebView 的编辑面）：一张 <see cref="RichTextBox"/> + 可切换显隐的工具条 / 搜索条，
/// 本期（issue #356）宿主为黄色桌面便签（<c>StickyDesktopService</c>）；设计上亦可复用到深色编辑器（<c>StickyNotePanel</c>）。
/// 存储仍是 Markdown——<see cref="Load"/> 把 Markdown 渲成 <see cref="FlowDocument"/> 供所见即所得编辑，
/// <see cref="GetMarkdown"/> 再回写为 Markdown 落库。
///
/// <para><b>能力</b>：图片粘贴 / 拖入 / 工具条插入（落盘走 <see cref="NoteImageService"/>，插入 Image 容器而非文本）；
/// <c>Ctrl+B</c>/<c>Ctrl+I</c> 切换选中粗体 / 斜体（<see cref="TextRange.ApplyPropertyValue"/>）。</para>
///
/// <para><b>粘贴净化</b>：外部富文本（Word/HTML）一律降级为纯文本插入——把外来的颜色 / 字体 / 字号挡在编辑器外
/// （子集本就表达不了这些，回写也会丢弃；直接不引入，避免"存盘后变样"的观感割裂）。粗斜体请用 <c>Ctrl+B/I</c> 施加。</para>
///
/// <para><b>主题纪律</b>（皮肤耦合门禁）：前景 / 插入符 / 背景经 <c>SetResourceReference</c> 按调用方注入的资源键取色
/// （黄便签传 BrushStickyNoteText/BG，深色编辑器传 BrushTextMain/BrushInputBG）；字号走 <see cref="UiTokens.Font"/>、
/// 圆角走 <see cref="ThemeTokens.Radius"/>、图标走 <see cref="UiIcons"/>（矢量，红线 10 禁 emoji）。本文件不写死颜色 / 字号 / 圆角字面量。</para>
/// </summary>
public partial class RichNoteEditor : Grid
{
    /// <summary>图片最大显示宽度（与 <c>MarkdownFlowRenderer</c> 同值；等比缩放，避免撑破窄便签。数值非门禁扫描项）。</summary>
    private const double ImageMaxWidth = 300;

    private readonly RichTextBox _rtb;
    private readonly StackPanel _toolsRow;    // 工具条容器（粗体 / 图片 / 折叠块）
    private readonly Grid _searchRow;         // 搜索条容器（b6 填充输入框与上/下一个）
    private readonly string _foregroundKey;   // 正文前景资源键：渲染文档 / 折叠块取色同源（黄便签=BrushStickyNoteText）
    private readonly string _fieldBgKey;      // 输入字段（搜索框）背景资源键（黄便签=白）
    private readonly string _fieldBorderKey;  // 输入字段边框 / 工具按钮悬停底资源键（黄便签=棕黄）
    private Button? _boldBtn;
    private Button? _imageBtn;
    private Button? _collapseBtn;
    private Button? _todoBtn;
    private Button? _linkBtn;
    private string _noteId = string.Empty;
    private bool _suppress;   // 程序回填文档时抑制 TextChanged（防误标脏）

    /// <summary>内容变化（用户编辑 / 插入图片）。宿主据此回写 Markdown 并调度落盘。程序 <see cref="Load"/> 不触发。</summary>
    public event EventHandler? TextChanged;

    /// <param name="foregroundKey">正文 / 插入符前景的主题资源键（如 BrushStickyNoteText、BrushTextMain）</param>
    /// <param name="backgroundKey">编辑器背景的主题资源键（如 BrushStickyNoteBG、BrushInputBG）；null → 透明（由宿主底色透出）</param>
    /// <param name="fieldBackgroundKey">输入字段（搜索框）背景资源键；null → BrushInputBG（深色编辑器）</param>
    /// <param name="fieldBorderKey">输入字段边框与工具按钮悬停底资源键；null → BrushBorder（深色编辑器）</param>
    public RichNoteEditor(string foregroundKey, string? backgroundKey = null,
        string? fieldBackgroundKey = null, string? fieldBorderKey = null)
    {
        _foregroundKey = foregroundKey;
        _fieldBgKey = fieldBackgroundKey ?? "BrushInputBG";
        _fieldBorderKey = fieldBorderKey ?? "BrushBorder";
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                        // 工具条（默认隐藏，宿主「工具」按钮切换）
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                        // 搜索条（默认隐藏，宿主「搜索」按钮 / Ctrl+F 切换）
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });   // 编辑区

        if (backgroundKey != null) SetResourceReference(BackgroundProperty, backgroundKey);

        _rtb = new RichTextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            IsDocumentEnabled = true,   // 承载 InlineUIContainer 图片
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(10, 6, 10, 10),
            FontSize = UiTokens.Font("body", 14),
            Document = MarkdownFlowRenderer.ToFlowDocument(null, foregroundKey),
            AllowDrop = true,
        };
        _rtb.SetResourceReference(Control.ForegroundProperty, foregroundKey);
        _rtb.SetResourceReference(RichTextBox.CaretBrushProperty, foregroundKey);
        Grid.SetRow(_rtb, 2);
        Children.Add(_rtb);

        // 工具条 / 搜索条：先建后填，默认折叠（宿主顶栏按钮切换可见性）
        _toolsRow = BuildToolbar();
        _toolsRow.Visibility = Visibility.Collapsed;
        Grid.SetRow(_toolsRow, 0);
        Children.Add(_toolsRow);

        _searchRow = BuildSearchRow(foregroundKey);
        Grid.SetRow(_searchRow, 1);
        Children.Add(_searchRow);

        _rtb.TextChanged += (_, _) => { if (!_suppress) TextChanged?.Invoke(this, EventArgs.Empty); };
        _rtb.SelectionChanged += (_, _) => RefreshToolState();
        _rtb.PreviewKeyDown += OnPreviewKeyDown;
        _rtb.PreviewMouseLeftButtonDown += OnTodoClick;   // 点击矢量勾选框切换待办完成态（整行删除线）
        DataObject.AddPastingHandler(_rtb, OnPasting);
        _rtb.PreviewDragOver += OnPreviewDragOver;
        _rtb.Drop += OnDrop;
    }

    // ------------------------------------------------------------------
    // 公有 API
    // ------------------------------------------------------------------
    /// <summary>加载 Markdown 为可编辑富文本。<paramref name="noteId"/> 用于后续图片粘贴 / 拖入的落盘归属。</summary>
    public void Load(string? markdown, string noteId)
    {
        _noteId = noteId ?? string.Empty;
        _suppress = true;
        try
        {
            _rtb.Document = MarkdownFlowRenderer.ToFlowDocument(markdown, _foregroundKey);
            StickyLink.HookLinks(_rtb.Document);   // 文档重建后重挂超链接点击启动（issue #456）
            _rtb.ScrollToHome();
        }
        finally { _suppress = false; }
        // 重载后旧文档的折叠块 Section 已游离：清空搜索态（命中/为搜索展开的记录/查询框），
        // 避免还原/展开误操作旧块把正文搞出多份或弄丢（宿主 Open 刷新会反复 Load）
        if (_searchInput != null && _searchInput.Text.Length > 0) _searchInput.Text = string.Empty;
        _matches.Clear();
        _matchIndex = -1;
        _highlighted.Clear();   // 旧文档的命中区间已失效，直接弃（不对其施加清除）
        _searchExpanded.Clear();
        UpdateSearchCount();
        RefreshToolState();
    }

    /// <summary>把当前富文本回写为 Markdown（存储口径；子集外属性已归一化丢弃）。</summary>
    public string GetMarkdown() => FlowDocumentMarkdownWriter.Write(_rtb.Document);

    /// <summary>纯文本（「复制全文」用；含图片引用会缺失，故仅取文字）。</summary>
    public string PlainText
    {
        get
        {
            var doc = _rtb.Document;
            return doc == null ? string.Empty : new TextRange(doc.ContentStart, doc.ContentEnd).Text;
        }
    }

    /// <summary>是否为空（无文字且无图片）：以回写后的 Markdown 为准，图片会产出 <c>![](url)</c> 故非空。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(GetMarkdown());

    /// <summary>把编辑焦点交给内部 RichTextBox（宿主 Open/新建后调用）。</summary>
    public void FocusEditor()
    {
        try { _rtb.Focus(); } catch { }
    }

    /// <summary>工具条（粗体 / 图片 / 折叠块）可见性；宿主顶栏「工具」按钮切换。展开时刷新一次按钮门控。</summary>
    public bool ToolbarVisible
    {
        get => _toolsRow.Visibility == Visibility.Visible;
        set { _toolsRow.Visibility = value ? Visibility.Visible : Visibility.Collapsed; if (value) RefreshToolState(); }
    }

    /// <summary>搜索条可见性；宿主顶栏「搜索」按钮 / <c>Ctrl+F</c> 切换。展开时聚焦输入框，收起时清除匹配选区。</summary>
    public bool SearchVisible
    {
        get => _searchRow.Visibility == Visibility.Visible;
        set
        {
            _searchRow.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            if (value) { _searchInput?.Focus(); _searchInput?.SelectAll(); }
            else { _matches.Clear(); _matchIndex = -1; SetHighlights(false); RestoreCollapsedSearchBlocks(); UpdateSearchCount(); }
        }
    }

    // ------------------------------------------------------------------
    // 工具条
    // ------------------------------------------------------------------
    private StackPanel BuildToolbar()
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(6, 4, 6, 0),
        };
        _boldBtn = BuildToolButton("bold", Framework.Lang.T("common.bold"), (_, _) => ToggleBold());
        _imageBtn = BuildToolButton("image", Framework.Lang.T("common.image"), (_, _) => PickAndInsertImage());
        _collapseBtn = BuildToolButton("triangleRight", Framework.Lang.T("common.collapseBlock"), (_, _) => MakeCollapseBlock());
        _todoBtn = BuildToolButton("todo", Framework.Lang.T("common.todoItem"), (_, _) => InsertTodoItem());
        _linkBtn = BuildToolButton("globe", Framework.Lang.T("common.link"), (_, _) => StickyLink.InsertOrEdit(_rtb, _foregroundKey, () => TextChanged?.Invoke(this, EventArgs.Empty)));
        bar.Children.Add(_boldBtn);
        bar.Children.Add(_imageBtn);
        bar.Children.Add(_collapseBtn);
        bar.Children.Add(_todoBtn);
        bar.Children.Add(_linkBtn);
        return bar;
    }

    /// <summary>刷新工具按钮可用性：四个按钮均恒可用（有文档即可）。
    /// 粗体空选区作用于后续输入、折叠块空选区收光标所在当前块，故无需按选区禁用；
    /// 且 WPF 禁用元素不触发 MouseEnter/悬停态——恒可用才能保证四个按钮悬停浮动反馈一致。</summary>
    private void RefreshToolState()
    {
        var hasDoc = _rtb.Document != null;
        if (_boldBtn != null) _boldBtn.IsEnabled = hasDoc;
        if (_collapseBtn != null) _collapseBtn.IsEnabled = hasDoc;
        if (_todoBtn != null) _todoBtn.IsEnabled = hasDoc;   // 待办项无需选区，有文档即可插入
        if (_imageBtn != null) _imageBtn.IsEnabled = hasDoc;
        if (_linkBtn != null) _linkBtn.IsEnabled = hasDoc;   // 链接：有文档即可（空选区插 URL 链接，选区包裹，链接内编辑）
    }

    /// <summary>工具条按钮：透明底 + 矢量图标，悬停微高亮（走主题资源键，不写死颜色 / 圆角 / 字号）。
    /// 图标填色随 <see cref="_foregroundKey"/>（黄便签=棕黄）而非主题 text.main，否则浅黄底上白图标不可见。</summary>
    private Button BuildToolButton(string iconName, string tooltip, RoutedEventHandler onClick)
    {
        var icon = UiIcons.Create(iconName, 16);
        icon.SetResourceReference(System.Windows.Shapes.Path.FillProperty, _foregroundKey);
        var btn = new Button
        {
            Content = icon,
            Width = 26,
            Height = 24,
            Margin = new Thickness(0, 0, 4, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,   // 点击不夺焦：保留 RichTextBox 选区（粗体门控与施加都依赖它）
            ToolTip = tooltip,
        };
        // 去系统按钮 chrome：Border(背景随 TemplateBinding) 承载居中图标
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
        btn.MouseEnter += (_, _) => btn.SetResourceReference(Control.BackgroundProperty, _fieldBorderKey);
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        return btn;
    }

    // ------------------------------------------------------------------
    // 粗体 / 斜体（Ctrl+B / Ctrl+I + 工具条）
    // ------------------------------------------------------------------
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 收起态折叠块恒为单行（标题头）：本行内回车一律跳到块外新行（行首→上方、其余→下方），不在块内拆行
        if (e.Key == Key.Return && NewLineOutsideCollapsedDetails()) { e.Handled = true; return; }
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;
        if (e.Key == Key.B) { ToggleBold(); e.Handled = true; }
        else if (e.Key == Key.I) { ToggleItalic(); e.Handled = true; }
        else if (e.Key == Key.F) { SearchVisible = true; e.Handled = true; }
    }

    /// <summary>收起态折叠块只占一行（标题头）。光标在该行内按回车时，新行必须落在<b>块外</b>：
    /// 行首→块上方、行中/行末→块下方；标题头本身保持单行不被拆行。
    /// 光标在块的上/下行时本方法不命中，走默认编辑（即「块外操作」）。命中返回 true 由调用方标记已处理。</summary>
    private bool NewLineOutsideCollapsedDetails()
    {
        var caret = _rtb.CaretPosition;
        var para = caret.Paragraph;
        if (para == null) return false;
        if (para.Parent is not Section sec || sec.Tag is not DetailsState state) return false;
        if (state.Open || !ReferenceEquals(state.Summary, para)) return false;   // 仅收起态的标题头行
        var blocks = (sec.Parent as FlowDocument)?.Blocks ?? (sec.Parent as Section)?.Blocks;
        if (blocks == null) return false;
        // 标题头行首判定：摘要行以三角图标（InlineUIContainer）起头、不产出文字，故以「光标前无可见文字」为准，
        // 比 CompareTo(ContentStart) 稳（后者因三角占位几乎不成立，会把行首回车误判为行中→落到块下方）。
        bool atStart;
        try { atStart = string.IsNullOrEmpty(new TextRange(para.ContentStart, caret).Text); }
        catch { atStart = false; }
        var newPara = new Paragraph();   // 空段＝块外真换行；回写时空段不产出，未输入前不脏存盘
        if (atStart) blocks.InsertBefore(sec, newPara); else blocks.InsertAfter(sec, newPara);
        try { _rtb.CaretPosition = newPara.ContentStart; }
        catch { }
        _rtb.Focus();
        return true;
    }

    private void ToggleBold()
    {
        var sel = _rtb.Selection;
        // 选区已全粗 → 一次点击即取消；混合/全非粗 → 施加粗体
        var target = SelectionPropertyIsAll(TextElement.FontWeightProperty, FontWeights.Bold)
            ? FontWeights.Normal : FontWeights.Bold;
        sel.ApplyPropertyValue(TextElement.FontWeightProperty, target);
        _rtb.Focus();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleItalic()
    {
        var sel = _rtb.Selection;
        var target = SelectionPropertyIsAll(TextElement.FontStyleProperty, FontStyles.Italic)
            ? FontStyles.Normal : FontStyles.Italic;
        sel.ApplyPropertyValue(TextElement.FontStyleProperty, target);
        _rtb.Focus();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 选区内指定可继承文本属性是否<b>全</b>等于 <paramref name="value">（取生效值，含祖先 Span/Paragraph 继承）。
    /// 不用 <c>Selection.GetPropertyValue</c>：它只认选区内文本元素的局部值，Markdown <c>**粗体**</c> 渲染出的
    /// 祖先 Span 继承粗会返回 UnsetValue → 切换误判「非粗」先施加一次（用户要点两下才取消）。逐文本 run 走生效值才准。
    /// 空选区（光标）看相邻文本元素（优先 Forward，行末回退 Backward），保持光标处切换语义不变。
    /// </summary>
    private bool SelectionPropertyIsAll(DependencyProperty prop, object value)
    {
        var sel = _rtb.Selection;
        var start = sel.Start;
        var end = sel.End;
        if (start.CompareTo(end) == 0)
        {
            var el = start.GetAdjacentElement(LogicalDirection.Forward)
                  ?? start.GetAdjacentElement(LogicalDirection.Backward);
            return el is TextElement t && Equals(t.GetValue(prop), value);
        }
        var seenText = false;
        for (var pos = start; pos != null && pos.CompareTo(end) < 0; pos = pos.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (pos.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            seenText = true;
            if (pos.Parent is not TextElement te || !Equals(te.GetValue(prop), value)) return false;
        }
        return seenText;
    }

    // ------------------------------------------------------------------
    // 折叠块（选中 → <details>）
    // ------------------------------------------------------------------
    /// <summary>把选区覆盖的顶层块收成一个折叠块：首块首行作摘要（只显示这行 + ▶），
    /// 首块剩余行 + 其余块作正文（保留原格式），默认折叠。可点三角展开 / 收起。</summary>
    private void MakeCollapseBlock()
    {
        var sel = _rtb.Selection;
        if (sel.IsEmpty)
        {
            // 无选区：收光标所在的顶层块（当前段/当前块）——按钮恒可用，空选区也有明确行为而非死按钮。
            // 用 TextPointer.Paragraph 定位（比 CaretPosition.Parent 稳，后者在边界位置可能不是 Block）再上溯顶层块。
            Block? top = sel.Start.Paragraph;
            while (top != null && top.Parent is Block parent) top = parent;
            if (top == null) return;
            sel.Select(top.ElementStart, top.ElementEnd);
        }
        var doc = _rtb.Document;
        if (doc == null) return;
        try
        {
            var blocks = new List<Block>(doc.Blocks);
            int first = -1, last = -1;
            for (int i = 0; i < blocks.Count; i++)
            {
                var bs = blocks[i].ElementStart;
                var be = blocks[i].ElementEnd;
                if (first < 0 && sel.Start.CompareTo(bs) >= 0 && sel.Start.CompareTo(be) <= 0) first = i;
                if (sel.End.CompareTo(bs) >= 0 && sel.End.CompareTo(be) <= 0) last = i;
            }
            if (first < 0) first = 0;
            if (last < first) last = first;

            var removed = new List<Block>();
            for (int i = first; i <= last; i++) removed.Add(blocks[i]);

            // 摘要 = 首块首行；正文 = 首块剩余行 + 其余块
            var firstText = (new TextRange(removed[0].ElementStart, removed[0].ElementEnd).Text ?? string.Empty).TrimEnd('\r', '\n');
            var nl = firstText.IndexOfAny(new[] { '\r', '\n' });
            string summary, rest;
            if (nl < 0) { summary = firstText.Trim(); rest = string.Empty; }
            else { summary = firstText.Substring(0, nl).Trim(); rest = firstText.Substring(nl + 1).Trim('\r', '\n', ' '); }

            var body = new List<Block>();
            if (rest.Length > 0) body.Add(new Paragraph(new Run(rest)));
            for (int i = 1; i < removed.Count; i++) body.Add(removed[i]);

            var anchor = last + 1 < blocks.Count ? blocks[last + 1] : null;   // 被删区间之后的块，用于原位插回
            foreach (var b in removed) doc.Blocks.Remove(b);

            var section = DetailsBlock.Build(summary, body, open: false, RenderContext.Create(_foregroundKey));
            if (anchor != null) doc.Blocks.InsertBefore(anchor, section);
            else doc.Blocks.Add(section);

            try { _rtb.CaretPosition = section.ElementStart; } catch { }
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签折叠块创建失败: {ex.Message}");
        }
    }

    // 窗内搜索（Ctrl+F）：搜索条构建 / 查询 / 命中高亮 / 跳转 / 折叠块展开还原，
    // 均在 partial 分片 RichNoteEditor.Search.cs（控单文件体量，UI 解耦门禁）。

    // ------------------------------------------------------------------
    // 图片：工具条选取 / 粘贴 / 拖入 → 落盘 + 插入 Image 容器
    // ------------------------------------------------------------------
    private void PickAndInsertImage()
    {
        try
        {
            var dlg = new OpenFileDialog
            {
                Title = Framework.Lang.T("common.image"),
                Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp",
                CheckFileExists = true,
            };
            if (dlg.ShowDialog() != true) return;
            var png = NoteImageService.LoadImageFileToPng(NoteImageKind.StickyNote, dlg.FileName);
            if (png != null) InsertImageFromBytes(png);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签插入图片失败: {ex.Message}");
        }
    }

    private void OnPasting(object? sender, DataObjectPastingEventArgs e)
    {
        var data = e.DataObject;
        if (data?.GetDataPresent(DataFormats.Bitmap) == true)
        {
            e.CancelCommand();
            try
            {
                // 优先读真实剪贴板位图（截图工具多走此路径），回退到事件携带的 IDataObject
                var bytes = Clipboard.GetImage() is { } src ? NoteImageService.EncodePng(src)
                            : NoteImageService.ReadBitmapData(NoteImageKind.StickyNote, data);
                if (bytes != null) InsertImageFromBytes(bytes);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签粘贴图片失败: {ex.Message}");
            }
            return;
        }
        // 文本：降级为纯文本粘贴（挡掉外部颜色 / 字体 / 字号；粗斜体请用 Ctrl+B/I 施加）
        if (data?.GetDataPresent(DataFormats.UnicodeText) == true &&
            data.GetData(DataFormats.UnicodeText) is string text && !string.IsNullOrEmpty(text))
        {
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
            e.FormatToApply = DataFormats.UnicodeText;
        }
    }

    private void OnPreviewDragOver(object? sender, DragEventArgs e)
    {
        if (HasDroppableImage(e.Data)) { e.Effects = DragDropEffects.Copy; e.Handled = true; }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                    foreach (var f in files)
                    {
                        if (!IsImageFile(f)) continue;
                        var png = NoteImageService.LoadImageFileToPng(NoteImageKind.StickyNote, f);
                        if (png != null) InsertImageFromBytes(png);
                    }
            }
            else if (e.Data.GetDataPresent(DataFormats.Bitmap))
            {
                var png = NoteImageService.ReadBitmapData(NoteImageKind.StickyNote, e.Data);
                if (png != null) InsertImageFromBytes(png);
            }
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签拖入图片失败: {ex.Message}");
        }
    }

    /// <summary>把 PNG 字节落盘到本便签目录，并在光标处插入承载该图的 Image 容器（Tag 存 canonical url 供回写）。</summary>
    private void InsertImageFromBytes(byte[] pngBytes)
    {
        if (string.IsNullOrEmpty(_noteId))
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", "便签尚无 Id，无法保存图片");
            return;
        }
        var md = NoteImageService.SaveImage(NoteImageKind.StickyNote, _noteId, pngBytes);   // 形如 ![](https://sd-mdview.local/note-images/<id>/<hash>.png)
        var url = ExtractUrl(md);
        InsertAtCaret(BuildImage(url, pngBytes));
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InsertAtCaret(Image img)
    {
        var sel = _rtb.Selection;
        var pos = sel.IsEmpty ? _rtb.CaretPosition : sel.Start;
        if (!sel.IsEmpty) sel.Text = string.Empty;
        pos = pos.GetInsertionPosition(LogicalDirection.Forward);
        new InlineUIContainer(img, pos);
        var after = pos.GetPositionAtOffset(1, LogicalDirection.Forward);
        if (after != null) _rtb.CaretPosition = after;
        _rtb.Focus();
    }

    private static Image BuildImage(string url, byte[]? pngBytes)
    {
        var img = new Image
        {
            Tag = url,
            MaxWidth = ImageMaxWidth,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 2),
        };
        if (pngBytes is { Length: > 0 })
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = new MemoryStream(pngBytes);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                img.Source = bmp;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("StickyMarkdown", $"便签图片解码失败（保留引用）: {ex.Message}");
            }
        }
        return img;
    }

    private static string ExtractUrl(string md)
    {
        int a = md.IndexOf('('), b = md.LastIndexOf(')');
        return a >= 0 && b > a ? md.Substring(a + 1, b - a - 1) : string.Empty;
    }

    private static bool HasDroppableImage(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.Bitmap)) return true;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files)
                if (IsImageFile(f)) return true;
        return false;
    }

    private static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp";
    }

    // ------------------------------------------------------------------
    // 待办项（工具条插入 + 点击勾选框切换完成态）
    // ------------------------------------------------------------------
    /// <summary>插入待办项：在光标所在顶层块之后新建一个任务列表项（首内联为 <see cref="TodoCheckBox"/> 矢量勾选框），
    /// 光标落到勾选框之后待输入。回写时首内联的勾选态 → <c>- [ ] </c>，与渲染侧载入的任务列表同一表示。</summary>
    private void InsertTodoItem()
    {
        var doc = _rtb.Document;
        if (doc == null) return;
        try
        {
            // 顶层块：从光标向上找到父为 FlowDocument 的块，新待办插在其后（不打断当前行）
            var top = _rtb.CaretPosition.Parent as Block;
            while (top != null && top.Parent is Block parent) top = parent;

            var p = new Paragraph();
            p.Inlines.Add(TodoCheckBox.Build(isChecked: false, RenderContext.Create(_foregroundKey)));
            var li = new ListItem();
            li.Blocks.Add(p);
            var list = new List
            {
                MarkerStyle = TextMarkerStyle.None,   // 勾选框即标记，不再叠项目符号
                Padding = new Thickness(0),
                Tag = new FlowBlockMeta("ul"),        // 回写按无序列表处理（首内联是勾选框 → "- [ ] "）
            };
            list.ListItems.Add(li);
            if (top != null) doc.Blocks.InsertAfter(top, list);
            else doc.Blocks.Add(list);

            var caret = p.ContentStart.GetPositionAtOffset(1, LogicalDirection.Forward);   // 勾选框容器计 1 个符号位
            _rtb.CaretPosition = caret ?? p.ContentEnd;
            _rtb.Focus();
            TextChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签插入待办项失败: {ex.Message}");
        }
    }

    /// <summary>点击待办勾选框：由编辑面切换（切完才能标脏保存），并吞掉事件。
    /// Preview 事件先到编辑面、再到勾选框自身：不吞掉会被 <see cref="TodoCheckBox"/> 再切一次而回到原态。</summary>
    private void OnTodoClick(object sender, MouseButtonEventArgs e)
    {
        if (_rtb.Document == null) return;
        var state = HitTodoState(e.OriginalSource as DependencyObject) ?? HitTodoState(e.GetPosition(_rtb));
        if (state == null) return;

        TodoCheckBox.Toggle(state);
        e.Handled = true;   // 不落到文本上（否则移动光标 / 产生选区）
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>从命中元素沿可视树向上找待办勾选态（勾选框 Path 的 Tag）。</summary>
    private static TodoCheckState? HitTodoState(DependencyObject? src)
    {
        while (src is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            if (src is System.Windows.Shapes.Path { Tag: TodoCheckState st }) return st;
            src = VisualTreeHelper.GetParent(src);
        }
        return null;
    }

    /// <summary>兜底：按坐标在可视树里找勾选框（OriginalSource 不是它时——宿主可能把鼠标事件收在自己身上）。</summary>
    private TodoCheckState? HitTodoState(Point pt)
    {
        TodoCheckState? found = null;
        VisualTreeHelper.HitTest(_rtb, null,
            r =>
            {
                if (r.VisualHit is System.Windows.Shapes.Path { Tag: TodoCheckState st }) { found = st; return HitTestResultBehavior.Stop; }
                return HitTestResultBehavior.Continue;
            },
            new PointHitTestParameters(pt));
        return found;
    }
}
