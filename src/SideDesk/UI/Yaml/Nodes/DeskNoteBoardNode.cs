using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 记事列表的行视觉宿主节点：与 StickyBoardNode 同构。
/// 一行记事长什么样（22px 行高、hover 才显形的 ✕、预览文本、tooltip）归节点；
/// 每行的点击打开编辑器、删除、右键菜单由宿主在 Wire 阶段接线。
/// </summary>
public sealed class DeskNoteBoardNode
{
    private readonly List<(FrameworkElement Row, Button Delete)> _rows = new();

    private DeskNoteBoardNode() { }

    /// <summary>
    /// 工厂：按记事列表建行。<paramref name="editMode"/> 决定 ✕ 是否挂 hover 显隐。
    /// </summary>
    public static UIElement Create(IReadOnlyList<DeskNote> notes, bool editMode)
    {
        var node = new DeskNoteBoardNode();
        var panel = new StackPanel();
        foreach (var note in notes)
            panel.Children.Add(node.BuildRow(note, editMode));
        panel.Tag = node;
        return panel;
    }

    /// <summary>行与删除按钮（宿主 Wire 用）</summary>
    public IReadOnlyList<(FrameworkElement Row, Button Delete)> Rows => _rows;

    private UIElement BuildRow(DeskNote note, bool editMode)
    {
        var row = new DockPanel
        {
            Margin = new Thickness(2, 1, 2, 1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Height = 22
        };

        var delBtn = new Button
        {
            Content = "✕",
            Width = 18,
            Height = 18,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Framework.Lang.T("common.delete"),
            Visibility = Visibility.Collapsed,
            FontSize = UiTokens.Font("tiny")
        };
        UiTokens.SetBrush(delBtn, Control.ForegroundProperty, "text.muted");
        DockPanel.SetDock(delBtn, Dock.Right);
        row.Children.Add(delBtn);

        if (editMode)
        {
            row.MouseEnter += (_, _) => delBtn.Visibility = Visibility.Visible;
            row.MouseLeave += (_, _) => delBtn.Visibility = Visibility.Collapsed;
        }

        var text = new Emoji.Wpf.TextBlock
        {
            Text = note.Preview,
            FontSize = UiTokens.Font("small"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
        };
        UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");
        row.Children.Add(text);

        _rows.Add((row, delBtn));
        return row;
    }
}
