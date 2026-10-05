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
/// 的预览文本、内容超 200 字截断的 tooltip）是渲染职责，归节点；每行的点击打开编辑器、✕ 删除、
/// 右键菜单需要编辑器浮窗与配置保存，由宿主在 Wire 阶段按位置挂到对应元素上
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
    private readonly List<(FrameworkElement Row, Button Delete, Button Pin)> _rows = new();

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
        return panel;
    }

    /// <summary>行、删除按钮与钉选切换按钮（宿主 Wire 用）：Row 挂点击与右键菜单，Delete 挂删除，Pin 挂「钉选到桌面」切换。</summary>
    public IReadOnlyList<(FrameworkElement Row, Button Delete, Button Pin)> Rows => _rows;

    private UIElement BuildRow(StickyNote note, bool editMode)
    {
        var row = new DockPanel
        {
            Margin = new Thickness(2, 1, 2, 1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Height = 22
        };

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
        UiTokens.SetBrush(delBtn, Control.ForegroundProperty, "text.muted");
        DockPanel.SetDock(delBtn, Dock.Right);
        row.Children.Add(delBtn);

        // 钉选切换（issue #300）：checkbox 观感的小方块，选中填充强调色、未选为面板底色 + 边框（无钩子）。
        // 状态取自 note.Pinned —— 宿主切换后走 RenderPanels 整卡重绘，节点据最新数据重建视觉，不做实时翻转。
        var pin = new Button
        {
            Width = 13,
            Height = 13,
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Framework.Lang.T(note.Pinned ? "sticky.unpinFromDesktop" : "sticky.pinToDesktop")
        };
        UiTokens.SetBrush(pin, Control.BorderBrushProperty, "border");
        UiTokens.SetBrush(pin, Control.BackgroundProperty, note.Pinned ? "accent" : "bg.panel");
        DockPanel.SetDock(pin, Dock.Left);
        row.Children.Add(pin);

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
            ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
        };
        UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");
        row.Children.Add(text);

        _rows.Add((row, delBtn, pin));
        return row;
    }

}
