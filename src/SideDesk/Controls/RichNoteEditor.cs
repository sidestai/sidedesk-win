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
public class RichNoteEditor : Grid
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
    private TextBox? _searchInput;
    private TextBlock? _searchCount;
    private ScrollViewer? _rtbScroller;
    private readonly List<TextRange> _matches = new();   // 当前查询命中的区间（选区定位用，不改文档）
    private int _matchIndex = -1;                         // 当前定位到第几个命中
    private readonly List<Section> _searchExpanded = new();   // 为搜索而展开的折叠块（搜索结束还原，不污染原展开态 / 不落盘）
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
            _rtb.ScrollToHome();
        }
        finally { _suppress = false; }
        // 重载后旧文档的折叠块 Section 已游离：清空搜索态（命中/为搜索展开的记录/查询框），
        // 避免还原/展开误操作旧块把正文搞出多份或弄丢（宿主 Open 刷新会反复 Load）
        if (_searchInput != null && _searchInput.Text.Length > 0) _searchInput.Text = string.Empty;
        _matches.Clear();
        _matchIndex = -1;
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
            else { _matches.Clear(); _matchIndex = -1; RestoreCollapsedSearchBlocks(); UpdateSearchCount(); }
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
        bar.Children.Add(_boldBtn);
        bar.Children.Add(_imageBtn);
        bar.Children.Add(_collapseBtn);
        return bar;
    }

    /// <summary>按选区状态刷新工具按钮可用性：粗体 / 折叠块需非空选区；图片有光标即可（RichTextBox 恒有插入点）。</summary>
    private void RefreshToolState()
    {
        var hasSel = !_rtb.Selection.IsEmpty;
        if (_boldBtn != null) _boldBtn.IsEnabled = hasSel;
        if (_collapseBtn != null) _collapseBtn.IsEnabled = hasSel;
        if (_imageBtn != null) _imageBtn.IsEnabled = _rtb.Document != null;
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
        var cur = sel.GetPropertyValue(TextElement.FontWeightProperty);
        var target = cur is FontWeight fw && fw == FontWeights.Bold ? FontWeights.Normal : FontWeights.Bold;
        sel.ApplyPropertyValue(TextElement.FontWeightProperty, target);
        _rtb.Focus();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleItalic()
    {
        var sel = _rtb.Selection;
        var cur = sel.GetPropertyValue(TextElement.FontStyleProperty);
        var target = cur is FontStyle fs && fs == FontStyles.Italic ? FontStyles.Normal : FontStyles.Italic;
        sel.ApplyPropertyValue(TextElement.FontStyleProperty, target);
        _rtb.Focus();
        TextChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------
    // 折叠块（选中 → <details>）
    // ------------------------------------------------------------------
    /// <summary>把选区覆盖的顶层块收成一个折叠块：首块首行作摘要（只显示这行 + ▶），
    /// 首块剩余行 + 其余块作正文（保留原格式），默认折叠。可点三角展开 / 收起。</summary>
    private void MakeCollapseBlock()
    {
        var sel = _rtb.Selection;
        if (sel.IsEmpty) return;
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

    // ------------------------------------------------------------------
    // 窗内搜索（Ctrl+F）：输入框 + 上/下一个，选区定位到命中处（不改文档，纯选区高亮）
    // ------------------------------------------------------------------
    private Grid BuildSearchRow(string foregroundKey)
    {
        var row = new Grid { Margin = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // 输入框
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                        // 计数 n/m
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                        // 上一个
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                        // 下一个

        _searchInput = new TextBox
        {
            Height = 22,
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 0, 4, 0),
            FontSize = UiTokens.Font("body", 12),
            ToolTip = Framework.Lang.T("common.search"),
        };
        _searchInput.SetResourceReference(Control.BackgroundProperty, _fieldBgKey);
        _searchInput.SetResourceReference(Control.BorderBrushProperty, _fieldBorderKey);
        _searchInput.SetResourceReference(Control.ForegroundProperty, foregroundKey);
        _searchInput.SetResourceReference(TextBox.CaretBrushProperty, foregroundKey);
        _searchInput.TextChanged += (_, _) => RunSearch();
        _searchInput.PreviewKeyDown += OnSearchKeyDown;
        Grid.SetColumn(_searchInput, 0);
        row.Children.Add(_searchInput);

        _searchCount = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 4, 0),
            FontSize = UiTokens.Font("caption", 11),
        };
        _searchCount.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
        Grid.SetColumn(_searchCount, 1);
        row.Children.Add(_searchCount);

        var prev = BuildToolButton("triangleUp", Framework.Lang.T("common.findPrevious"), (_, _) => FindPrev());
        Grid.SetColumn(prev, 2);
        row.Children.Add(prev);
        var next = BuildToolButton("triangleDown", Framework.Lang.T("common.findNext"), (_, _) => FindNext());
        Grid.SetColumn(next, 3);
        row.Children.Add(next);
        return row;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) FindPrev(); else FindNext();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { SearchVisible = false; FocusEditor(); e.Handled = true; }
    }

    /// <summary>重算当前查询的全部命中（大小写不敏感）并定位到第一个；查询为空则清空。
    /// 支持折叠块内搜索：搜索期间展开全部折叠块（否则其正文已摘出可视树、扫不到也无法选中 / 滚动定位），
    /// 命中所在块保持展开并高亮；查询清空 / 关闭搜索时还原展开态。</summary>
    private void RunSearch()
    {
        _matches.Clear();
        _matchIndex = -1;
        var q = _searchInput?.Text ?? string.Empty;
        if (q.Length == 0)
        {
            RestoreCollapsedSearchBlocks();   // 清空查询：还原为搜索而展开的折叠块
        }
        else
        {
            EnsureAllDetailsExpanded();       // 幂等：仅展开当前收起的，避免逐键闪烁
            _matches.AddRange(FindMatches(q));
        }
        UpdateSearchCount();
        if (_matches.Count > 0) { _matchIndex = 0; SelectMatch(); }
    }

    /// <summary>在文档里查找 <paramref name="q"/> 的全部命中（大小写不敏感、不重叠），返回选区区间（不改文档）。</summary>
    private List<TextRange> FindMatches(string q)
    {
        var result = new List<TextRange>();
        if (string.IsNullOrEmpty(q) || _rtb.Document == null) return result;
        var (text, starts) = FlattenDocument();
        int from = 0;
        while (from <= text.Length - q.Length)
        {
            int idx = text.IndexOf(q, from, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            var start = starts[idx];
            var end = idx + q.Length < starts.Count ? starts[idx + q.Length] : _rtb.Document.ContentEnd;
            result.Add(new TextRange(start, end));
            from = idx + q.Length;   // 不重叠命中
        }
        return result;
    }

    /// <summary>搜索期间展开全部折叠块（含嵌套，迭代到稳定）。幂等：只展开当前收起的，已展开的不再触碰（避免逐键闪烁）。
    /// 展开是结构变更→抑制 TextChanged（搜索不应标脏 / 触发落盘）；本次展开的块记入 <see cref="_searchExpanded"/> 供搜索结束时还原。</summary>
    private void EnsureAllDetailsExpanded()
    {
        var doc = _rtb.Document;
        if (doc == null) return;
        var prev = _suppress; _suppress = true;
        try
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                var visible = new List<Section>();
                CollectDetailsSections(doc.Blocks, visible);
                foreach (var s in visible)
                {
                    if (s.Tag is DetailsState st && !st.Open)
                    {
                        DetailsBlock.Toggle(s);   // 展开：把 Hidden 正文插回 Section
                        if (!_searchExpanded.Contains(s)) _searchExpanded.Add(s);
                        changed = true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"搜索展开折叠块失败: {ex.Message}");
        }
        finally { _suppress = prev; }
    }

    /// <summary>把为搜索而展开的折叠块收回（还原搜索前的展开态）；抑制 TextChanged。</summary>
    private void RestoreCollapsedSearchBlocks()
    {
        if (_searchExpanded.Count == 0) return;
        var prev = _suppress; _suppress = true;
        try
        {
            foreach (var s in _searchExpanded)
            {
                try { if (s.Tag is DetailsState st && st.Open) DetailsBlock.Toggle(s); }   // 收回
                catch { }
            }
        }
        finally { _suppress = prev; }
        _searchExpanded.Clear();
    }

    /// <summary>递归收集文档中全部折叠块 Section（含列表 / 表格 / 嵌套 Section 内的）。</summary>
    private static void CollectDetailsSections(BlockCollection blocks, List<Section> result)
    {
        foreach (var b in blocks)
        {
            switch (b)
            {
                case Section sec:
                    if (sec.Tag is DetailsState) result.Add(sec);
                    CollectDetailsSections(sec.Blocks, result);   // 展开后可见子块（含嵌套 details）
                    break;
                case System.Windows.Documents.List list:
                    foreach (var li in list.ListItems) CollectDetailsSections(li.Blocks, result);
                    break;
                case System.Windows.Documents.Table table:
                    foreach (var rg in table.RowGroups)
                        foreach (var row in rg.Rows)
                            foreach (var cell in row.Cells)
                                CollectDetailsSections(cell.Blocks, result);
                    break;
            }
        }
    }

    /// <summary>把文档展平为「纯文本 + 每字符起始 TextPointer」，供精确回映命中区间（跳过图片等非文本元素，段落标记不计入）。</summary>
    private (string Text, List<TextPointer> Starts) FlattenDocument()
    {
        var sb = new StringBuilder();
        var starts = new List<TextPointer>();
        var doc = _rtb.Document;
        var end = doc.ContentEnd;
        var pos = doc.ContentStart;
        while (pos != null && pos.CompareTo(end) < 0)
        {
            var run = pos.GetTextInRun(LogicalDirection.Forward);
            if (!string.IsNullOrEmpty(run))
            {
                for (int i = 0; i < run.Length; i++)
                {
                    var p = pos.GetPositionAtOffset(i, LogicalDirection.Forward);
                    if (p == null) break;
                    sb.Append(run[i]);
                    starts.Add(p);
                }
                var adv = pos.GetPositionAtOffset(run.Length, LogicalDirection.Forward);
                if (adv == null) break;
                pos = adv;
            }
            else
            {
                var next = pos.GetNextContextPosition(LogicalDirection.Forward);
                if (next == null) break;
                pos = next;
            }
        }
        return (sb.ToString(), starts);
    }

    private void FindNext()
    {
        if (_matches.Count == 0) return;
        _matchIndex = (_matchIndex + 1) % _matches.Count;
        SelectMatch();
    }

    private void FindPrev()
    {
        if (_matches.Count == 0) return;
        _matchIndex = (_matchIndex - 1 + _matches.Count) % _matches.Count;
        SelectMatch();
    }

    private void SelectMatch()
    {
        if (_matchIndex < 0 || _matchIndex >= _matches.Count) { UpdateSearchCount(); return; }
        try
        {
            var r = _matches[_matchIndex];
            _rtb.Selection.Select(r.Start, r.End);   // 选区即高亮（不夺输入框焦点，故为非活动灰底）
            ScrollMatchIntoView(r);
        }
        catch { /* 文档已变、指针失效：下次输入会重算 */ }
        UpdateSearchCount();
    }

    private void ScrollMatchIntoView(TextRange range)
    {
        try
        {
            if (_rtbScroller == null) _rtbScroller = _rtb.Template?.FindName("PART_ContentHost", _rtb) as ScrollViewer;
            if (_rtbScroller == null) return;
            var rect = range.Start.GetCharacterRect(LogicalDirection.Forward);
            var target = _rtbScroller.VerticalOffset + rect.Y - _rtbScroller.ViewportHeight / 2;
            _rtbScroller.ScrollToVerticalOffset(Math.Max(0, target));
        }
        catch { }
    }

    private void UpdateSearchCount()
    {
        if (_searchCount == null) return;
        var q = _searchInput?.Text ?? string.Empty;
        _searchCount.Text = q.Length == 0 ? string.Empty
            : _matches.Count == 0 ? Framework.Lang.T("common.noMatches")
            : (_matchIndex + 1) + "/" + _matches.Count;
    }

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
}
