using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 便签列表的**行视觉**宿主节点（[UI-2] #72 Stage 4e 批次，ADR-0017 §5 宿主节点路线，
/// 同 <see cref="SignalLightBoardNode"/> / <see cref="CarouselNode"/>）。
///
/// <para><b>边界刻意划在这里</b>：一行便签长什么样（22px 行高、hover 才显形的 ✕、可渲染彩色 emoji
/// 的预览文本、内容超 200 字截断的 tooltip）是渲染职责，归节点；每行的点击切换黄色桌面便签显隐、✕ 删除、
/// 右键菜单需要桌面悬浮窗与配置保存，由宿主在 Wire 阶段按位置挂到对应元素上
/// （<see cref="Rows"/> 的契约：第 i 行 ↔ 传给 <see cref="Create"/> 的第 i 条便签）。</para>
///
/// <para><b>视觉逐项搬自旧实现</b>（<c>NativeModePanel.BuildPanelStickyNoteItem</c>）：行外边距 2,1,2,1 /
/// 行高 22 / Dock 右侧 18×18 透明 ✕（弱化文字色、无边框、tiny 字号）/ 预览文本主文字色、末端省略号 /
/// tooltip 超 200 字截断加省略号。<b>一处有意的行为变化</b>：预览文本旧实现是写死的字号 11
/// （**不**随字号设置缩放），这里走字号 token（small=11）—— 与 <see cref="CarouselNode"/> 空态提示同款处理，
/// 1px 级缩放语义统一，外观在默认字号下不变。</para>
///
/// <para>字号与颜色全部经 token 表取资源键（新文件的主题耦合额度为 0，同 CarouselNode）：
/// 不出现资源键字符串查找、字号字面量、颜色字面量。⚠️ 说这些话时**不能把被禁模式原样写进注释** ——
/// <c>check-theme-coupling</c> 是纯词法扫描，注释里的模式串一样会让自己变红（本文件第一版就这么翻的车）。</para>
/// </summary>
public sealed class StickyBoardNode
{
    private readonly List<(FrameworkElement Row, Button Delete)> _rows = new();
    private readonly List<string> _ids = new();                  // 每行对应的便签 Id（与 _rows 同序），供焦点圈/高亮刷新匹配（#480/#490）
    private readonly List<Emoji.Wpf.TextBlock> _texts = new();   // 每行预览文本（与 _rows 同序），供高亮局部刷新（#490）
    private readonly List<bool> _highlight = new();              // 每行「是否高亮」＝钉选且桌面窗显示中（与 _rows 同序），决定高亮背景与焦点圈配色（#490 后续）
    private bool _tracking;                        // 是否已订阅 StickyDesktopService 的 ActiveChanged/HighlightChanged（挂/摘幂等）

    private StickyBoardNode() { }

    /// <summary>
    /// 工厂：按便签列表建行。<paramref name="editMode"/> 决定 ✕ 是否挂 hover 显隐
    /// （编辑模式是宿主的面板状态，经数据源的 <c>sn.editMode</c> 传进来 —— 节点不读宿主状态）。
    /// </summary>
    public static UIElement Create(IReadOnlyList<StickyNote> notes, bool editMode)
    {
        var node = new StickyBoardNode();
        var panel = new StackPanel();
        foreach (var note in notes)
            panel.Children.Add(node.BuildRow(note, editMode));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        // 「当前焦点便签」选中圈（#480）：节点自持订阅活动便签变化，随面板 Loaded/Unloaded 挂/摘
        // （静态事件不退订会泄漏节点；挂/摘幂等，整卡重绘时旧面板 Unloaded 自动退订）
        panel.Loaded += (_, _) => node.AttachActiveTracking();
        panel.Unloaded += (_, _) => node.DetachActiveTracking();
        return panel;
    }

    /// <summary>行与删除按钮（宿主 Wire 用）：Row 挂点击（切换黄色桌面便签显隐）与右键菜单，Delete 挂删除。</summary>
    public IReadOnlyList<(FrameworkElement Row, Button Delete)> Rows => _rows;

    private UIElement BuildRow(StickyNote note, bool editMode)
    {
        // 整行做成一枚「按压开关」（issue #300 交互调整）：点整行 = 切换黄色桌面便签的显隐
        // （宿主 Wire 挂 ToggleStickyWindow，不再打开深色编辑浮窗；编辑改在黄色便签内进行）。
        // 高亮背景 =「已钉选 且 桌面窗显示中」（#490 后续；非钉选的 peek 弹窗不高亮）：高亮 = accent 底 + onAccent 文字；否则透明底 + 主文字色。
        // 初值见下方 highlight；之后的开/关窗、图钉切钉选由 StickyDesktopService.HighlightChanged 事件局部刷新（不整卡重绘、无闪烁）。
        var row = new Border
        {
            Margin = new Thickness(2, 1, 2, 1),
            Padding = new Thickness(6, 0, 6, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Height = 22,
            CornerRadius = Services.ThemeTokens.Radius(4),
            Background = System.Windows.Media.Brushes.Transparent,   // 常态透明：仍给一个画刷，保证空白处也能命中点击
            // 选中圈（#480）恒占 1px 边框位（默认透明），焦点命中时只换 BorderBrush → 不引起行内布局跳动
            BorderThickness = new Thickness(1),
            BorderBrush = System.Windows.Media.Brushes.Transparent,
        };

        var inner = new DockPanel();

        var delBtn = new Button
        {
            Content = "✕",   // ✕（与旧实现同一字形）
            Width = 18,
            Height = 18,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Framework.Lang.T("common.delete"),
            Visibility = Visibility.Collapsed,
            FontSize = UiTokens.Font("tiny")   // 旧实现 FS(10)；token tiny=10，缩放语义一致
        };
        // ✕ 文字色随高亮态走，统一在 ApplyHighlightVisual 里设（#490）
        DockPanel.SetDock(delBtn, Dock.Right);
        inner.Children.Add(delBtn);

        if (editMode)
        {
            // hover 显隐只在编辑模式挂（绑定模式下 ✕ 从不出现）—— 与旧实现同点
            row.MouseEnter += (_, _) => delBtn.Visibility = Visibility.Visible;
            row.MouseLeave += (_, _) => delBtn.Visibility = Visibility.Collapsed;
        }

        // 预览用 Emoji.Wpf.TextBlock：便签内容可含 emoji（与 Text 节点的 emoji: true 同因）
        var text = new Emoji.Wpf.TextBlock
        {
            Text = note.Preview,
            FontSize = UiTokens.Font("small"),   // 旧实现裸字面量 11，见类注释
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = BuildTooltip(note.Content)
        };
        inner.Children.Add(text);   // 高亮（row 背景 + text/✕ 前景）统一在 ApplyHighlightVisual 里设（#490）

        row.Child = inner;
        var i = _rows.Count;
        _rows.Add((row, delBtn));
        _ids.Add(note.Id);
        _texts.Add(text);
        // 高亮＝钉选且显示中；显示态初值兜住开机恢复（恢复循环可能在建行之后才 Open，用 Pinned&&!DeskClosed 预测将被恢复）
        var highlight = note.Pinned && (Services.StickyDesktopService.IsOpen(note.Id) || !note.DeskClosed);
        _highlight.Add(highlight);
        ApplyHighlightVisual(i, highlight);
        return row;
    }

    /// <summary>
    /// 行 tooltip 文本：原始 Markdown 直接展示会漏出图片网址、折叠块标签与多余空行（用户反馈），
    /// 先清洗成可读纯文本再按 200 字截断（与旧实现同截断口径）。纯函数，可单测。
    /// </summary>
    internal static string? BuildTooltip(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var s = content;
        // 图片 ![alt](url) → 仅保留 alt 文字（去掉网址与图片语法）
        s = System.Text.RegularExpressions.Regex.Replace(s, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        // 折叠块标记 <details ...> / <summary ...> / </...> → 去掉标记、保留 summary 内文字
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?(?:details|summary)\b[^>]*>", "");
        // 多余空行（连续换行）→ 单个换行；再去首尾空白
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(?:\r?\n[ \t]*){2,}", "\n").Trim();
        if (s.Length == 0) return null;
        return s.Length > 200 ? s.Substring(0, 200) + "..." : s;
    }

    /// <summary>订阅「当前焦点便签」与「窗口显示态」变化并立即应用一次视觉（面板 Loaded 时；幂等）。</summary>
    private void AttachActiveTracking()
    {
        if (_tracking) return;
        _tracking = true;
        Services.StickyDesktopService.ActiveChanged += OnActiveChanged;
        Services.StickyDesktopService.HighlightChanged += OnHighlightChanged;
        OnActiveChanged();
    }

    /// <summary>退订（面板 Unloaded / 整卡重绘时；幂等，避免静态事件泄漏节点）。</summary>
    private void DetachActiveTracking()
    {
        if (!_tracking) return;
        _tracking = false;
        Services.StickyDesktopService.ActiveChanged -= OnActiveChanged;
        Services.StickyDesktopService.HighlightChanged -= OnHighlightChanged;
    }

    // 「当前焦点便签」变化（#480）：重画所有行的焦点圈（命中行画、其余清）
    private void OnActiveChanged()
    {
        for (var i = 0; i < _rows.Count; i++) ApplyActiveRing(i);
    }

    // 高亮态变化（开/关窗、图钉切钉选）：局部刷新对应行高亮背景，不整卡重绘
    private void OnHighlightChanged(string id, bool highlight)
    {
        for (var i = 0; i < _ids.Count; i++)
            if (_ids[i] == id) { ApplyHighlightVisual(i, highlight); break; }
    }

    // 应用一行的高亮背景（供 BuildRow 初始化与 HighlightChanged 局部刷新共用）：
    // 高亮＝accent 底 + onAccent 文字/✕；否则透明底 + 主文字色 + 弱化 ✕。随后重画焦点圈（其颜色依赖底色）。
    private void ApplyHighlightVisual(int i, bool highlight)
    {
        if (i < 0 || i >= _rows.Count || _rows[i].Row is not Border row) return;
        var text = i < _texts.Count ? _texts[i] : null;
        var del = _rows[i].Delete;
        if (highlight)
        {
            UiTokens.SetBrush(row, Border.BackgroundProperty, "accent");
            if (text != null) UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.onAccent");
            UiTokens.SetBrush(del, Control.ForegroundProperty, "text.onAccent");
        }
        else
        {
            row.Background = System.Windows.Media.Brushes.Transparent;
            if (text != null) UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");
            UiTokens.SetBrush(del, Control.ForegroundProperty, "text.muted");
        }
        if (i < _highlight.Count) _highlight[i] = highlight;
        ApplyActiveRing(i);
    }

    // 画/清单行焦点圈（#480）：仅「当前焦点便签」命中行画，颜色按该行是否高亮（accent 底）选——
    // 高亮的行是 accent 底 → 圈用 onAccent；未高亮的行是透明底 → 圈用 accent。
    // 圈走边框、高亮走背景，互不干扰。
    private void ApplyActiveRing(int i)
    {
        if (i < 0 || i >= _rows.Count || _rows[i].Row is not Border row) return;
        var activeId = Services.StickyDesktopService.ActiveNoteId;
        var isActive = activeId != null && i < _ids.Count && _ids[i] == activeId;
        if (!isActive) { row.BorderBrush = System.Windows.Media.Brushes.Transparent; return; }
        var highlight = i < _highlight.Count && _highlight[i];
        UiTokens.SetBrush(row, Border.BorderBrushProperty, highlight ? "text.onAccent" : "accent");
    }

}
