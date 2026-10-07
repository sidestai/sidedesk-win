using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Services;
using SideDesk.UI.Yaml;

namespace SideDesk.Controls;

/// <summary>
/// <see cref="RichNoteEditor"/> 的窗内搜索分片（Ctrl+F）：输入框 + 上/下一个 + 命中高亮。
/// 拆 partial 仅为控制单文件体量（UI 解耦门禁：非基线文件 ≤800 行），与主分片同一类。
///
/// <para><b>命中高亮</b>：全部命中施加淡底、当前命中施加浓底（<c>TextElement.BackgroundProperty</c>）。
/// 焦点在搜索框时 RichTextBox 选区不渲染，故高亮不依赖选区；笔刷取正文前景色降透明度，
/// 随主题 / 宿主面自适应（黄便签=棕黄底、深色编辑器=浅底），不写死颜色字面量（皮肤耦合门禁）。
/// 施加 / 清除都是结构变更（会拆 Run/Span）→ 一律 <c>_suppress</c> 抑制 TextChanged（不标脏 / 不落盘）；
/// 背景色不入 Markdown 子集，回写时自然丢弃，故不污染存储。</para>
///
/// <para><b>折叠块内搜索</b>：搜索期间展开全部折叠块（否则其正文已摘出可视树、扫不到也无法选中 / 滚动定位），
/// 命中所在块保持展开；查询清空 / 关闭搜索时还原展开态（<see cref="_searchExpanded"/>）。</para>
/// </summary>
public partial class RichNoteEditor
{
    private const double HighlightLight = 0.22;    // 其余命中高亮底透明度
    private const double HighlightStrong = 0.45;   // 当前命中高亮底透明度

    private TextBox? _searchInput;
    private TextBlock? _searchCount;
    private ScrollViewer? _rtbScroller;
    private readonly List<TextRange> _matches = new();   // 当前查询命中的区间（选区定位用，不改文档）
    private readonly List<TextRange> _highlighted = new();   // 已施加高亮底的命中区间（重算/关闭时清除）
    private TextRange? _currentHighlight;                    // 当前命中（浓底）；跳转时先把上一个降回淡底
    private int _matchIndex = -1;                         // 当前定位到第几个命中
    private readonly List<Section> _searchExpanded = new();   // 为搜索而展开的折叠块（搜索结束还原，不污染原展开态 / 不落盘）

    // ------------------------------------------------------------------
    // 搜索条构建 / 键位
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

        // 上/下一个按钮由 BuildToolButton 造成 Focusable=false（点击不夺焦，为的是保住正文选区），
        // 于是焦点仍留在搜索框——而焦点在搜索框时 RichTextBox 选区不渲染，用户看不到跳转、光标也没进正文。
        // 故点击导航后显式把焦点交给正文（FocusEditor），让命中选区可见、光标落到内容框；
        // 回车翻页（OnSearchKeyDown）不在此列：焦点须留在搜索框才能连续按 Enter 循环。
        var prev = BuildToolButton("triangleUp", Framework.Lang.T("common.findPrevious"), (_, _) => { FindPrev(); FocusEditor(); });
        Grid.SetColumn(prev, 2);
        row.Children.Add(prev);
        var next = BuildToolButton("triangleDown", Framework.Lang.T("common.findNext"), (_, _) => { FindNext(); FocusEditor(); });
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

    // ------------------------------------------------------------------
    // 查询 / 高亮
    // ------------------------------------------------------------------
    /// <summary>重算当前查询的全部命中（大小写不敏感）并定位到第一个；查询为空则清空并还原折叠块。</summary>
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
        SetHighlights(_matches.Count > 0);    // 全部命中加淡底；当前命中再由 SelectMatch 加浓底
        UpdateSearchCount();
        if (_matches.Count > 0) { _matchIndex = 0; SelectMatch(); }
    }

    /// <summary>给全部命中施加 / 清除高亮底；抑制 TextChanged（高亮不应标脏 / 触发落盘）。</summary>
    private void SetHighlights(bool on)
    {
        var prev = _suppress; _suppress = true;
        try
        {
            foreach (var r in _highlighted)
            { try { r.ApplyPropertyValue(TextElement.BackgroundProperty, Brushes.Transparent); } catch { } }   // 静默: 清旧高亮，指针失效下次重算
            _highlighted.Clear();
            _currentHighlight = null;
            if (!on) return;
            var brush = MakeHighlightBrush(HighlightLight);
            foreach (var r in _matches)
            {
                try { r.ApplyPropertyValue(TextElement.BackgroundProperty, brush); _highlighted.Add(r); }
                catch { }   // 静默: 指针失效，下次输入重算
            }
        }
        finally { _suppress = prev; }
    }

    /// <summary>高亮笔刷：取正文前景色降透明度——随主题与宿主面自适应；无主题环境（单测 headless）回落中性灰。</summary>
    private SolidColorBrush MakeHighlightBrush(double opacity)
    {
        var color = (_rtb.Foreground as SolidColorBrush)?.Color ?? Brushes.Gray.Color;
        return new SolidColorBrush(color) { Opacity = opacity };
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

    // ------------------------------------------------------------------
    // 上/下一个跳转
    // ------------------------------------------------------------------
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

    /// <summary>定位到当前命中：浓底标示 + 选区同步 + 滚动居中。</summary>
    private void SelectMatch()
    {
        if (_matchIndex < 0 || _matchIndex >= _matches.Count) { UpdateSearchCount(); return; }
        try
        {
            var r = _matches[_matchIndex];
            var prev = _suppress; _suppress = true;
            try
            {
                if (_currentHighlight != null)
                { try { _currentHighlight.ApplyPropertyValue(TextElement.BackgroundProperty, MakeHighlightBrush(HighlightLight)); } catch { } }   // 静默: 降淡旧命中，指针失效不影响本次定位
                try { r.ApplyPropertyValue(TextElement.BackgroundProperty, MakeHighlightBrush(HighlightStrong)); _currentHighlight = r; } catch { }   // 静默: 指针失效，下次输入重算
            }
            finally { _suppress = prev; }
            _rtb.Selection.Select(r.Start, r.End);   // 选区同步（供复制等），视觉高亮靠背景
            ScrollMatchIntoView(r);
        }
        catch { }   // 静默: 文档已变、指针失效，下次输入会重算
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
        catch { }   // 静默: 滚动定位失败不影响搜索结果，指针可能已失效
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
    // 折叠块展开 / 还原（搜索期间）
    // ------------------------------------------------------------------
    /// <summary>搜索期间展开全部折叠块（含嵌套，迭代到稳定）。幂等：只展开当前收起的，已展开的不再触碰（避免逐键闪烁）。
    /// 展开是结构变更→抑制 TextChanged；本次展开的块记入 <see cref="_searchExpanded"/> 供搜索结束时还原。</summary>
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
                catch { }   // 静默: 单个折叠块还原失败不中断其余块的还原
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
}
