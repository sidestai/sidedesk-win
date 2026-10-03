using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 剪贴板收藏列表的**行视觉**宿主节点（[UI-2] #72 Stage 4e 批次，与 <see cref="StickyBoardNode"/> /
/// <see cref="TodoBoardNode"/> 同形）。
///
/// <para><b>边界</b>：行的视觉与 hover 显隐（24px 行、右侧两个 20×20 透明按钮、预览文本的截断与悬停提示）
/// 归节点；写入剪贴板、粘贴到前台窗口、删除落库、右键菜单，以及「从历史弹窗拖条目进来」全在宿主。
/// 宿主还会在同一批行上另挂 MouseEnter 以**先记录外部前台窗口**（点击侧边栏会抢焦点，粘贴目标须在激活前
/// 捕获）—— 与节点的 hover 显隐是两个互不干扰的处理器，顺序由 WPF 依次调用。</para>
///
/// <para><b>旧实现的行为逐项保留</b>：预览取首行、超 40 字截断（两处都补省略号）；悬停提示超 200 字截断；
/// 删除按钮**仅编辑模式**悬停可见；复制按钮在两种模式下都可悬停；整行可命中（透明背景）。</para>
///
/// <para>字号与颜色全走 token（新文件的主题耦合额度为 0）：预览 small、复制按钮 smallPlus、
/// 删除按钮 tiny（=旧实现的 FS(10)）；颜色为 text.main / text.secondary / text.muted。</para>
/// </summary>
public sealed class ClipboardBoardNode
{
    private readonly List<(FrameworkElement Row, Button Copy, Button Delete)> _rows = new();

    private ClipboardBoardNode() { }

    /// <summary>工厂：按收藏列表建行（顺序由数据源定：收藏时间倒序）。</summary>
    public static UIElement Create(IReadOnlyList<ClipboardSavedItem> items, bool editMode)
    {
        var node = new ClipboardBoardNode();
        var panel = new StackPanel();
        foreach (var clip in items)
            panel.Children.Add(node.BuildRow(clip, editMode));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Row 挂点击/悬停捕获/右键菜单，Copy 与 Delete 各挂动作。</summary>
    public IReadOnlyList<(FrameworkElement Row, Button Copy, Button Delete)> Rows => _rows;

    /// <summary>预览文本：首行 + 超 40 字截断（两处都补省略号）—— 逐字搬自旧实现，单独成纯函数供测试</summary>
    public static string DisplayText(string content)
    {
        var text = content ?? "";
        int newline = text.IndexOfAny(new[] { '\n', '\r' });
        if (newline >= 0) text = text.Substring(0, newline) + "…";
        if (text.Length > 40) text = text.Substring(0, 40) + "…";
        return text;
    }

    private UIElement BuildRow(ClipboardSavedItem clip, bool editMode)
    {
        var row = new DockPanel
        {
            Margin = new Thickness(0, 2, 0, 2),
            Height = 24,
            Background = Brushes.Transparent   // 整行可命中：无背景的空白区域不响应点击
        };

        var delBtn = new Button
        {
            Content = "✕",
            Width = 20,
            Height = 20,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = Framework.Lang.T("common.delete"),
            Visibility = Visibility.Collapsed,
            FontSize = TokenFont("tiny")   // 旧实现 FS(10)
        };
        SetBrush(delBtn, Control.ForegroundProperty, "text.muted");
        DockPanel.SetDock(delBtn, Dock.Right);
        row.Children.Add(delBtn);

        var copyBtn = new Button
        {
            Content = "⎘",
            Width = 20,
            Height = 20,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = Framework.Lang.T("common.copyToClipboard"),
            Visibility = Visibility.Collapsed,
            FontSize = TokenFont("smallPlus")   // 旧实现写死的 12
        };
        SetBrush(copyBtn, Control.ForegroundProperty, "text.secondary");
        DockPanel.SetDock(copyBtn, Dock.Right);
        row.Children.Add(copyBtn);

        var preview = new Emoji.Wpf.TextBlock
        {
            Text = DisplayText(clip.Content),
            FontSize = TokenFont("small"),   // 旧实现写死的 11
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = (clip.Content ?? "").Length > 200
                ? clip.Content!.Substring(0, 200) + "..."
                : clip.Content
        };
        SetBrush(preview, TextBlock.ForegroundProperty, "text.main");
        row.Children.Add(preview);

        // hover 显隐：删除按钮仅编辑模式可见，复制按钮两种模式都可用
        if (editMode)
        {
            row.MouseEnter += (_, _) => { delBtn.Visibility = Visibility.Visible; copyBtn.Visibility = Visibility.Visible; };
            row.MouseLeave += (_, _) => { delBtn.Visibility = Visibility.Collapsed; copyBtn.Visibility = Visibility.Collapsed; };
        }
        else
        {
            row.MouseEnter += (_, _) => copyBtn.Visibility = Visibility.Visible;
            row.MouseLeave += (_, _) => copyBtn.Visibility = Visibility.Collapsed;
        }

        _rows.Add((row, copyBtn, delBtn));
        return row;
    }

    /// <summary>语义色 → 资源引用（节点自绘无法走 <c>ApplyBrush</c>；键经 token 表取，不出现键字面量）</summary>
    private static void SetBrush(FrameworkElement el, DependencyProperty prop, string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", semantic);
        if (key != null) el.SetResourceReference(prop, key);
    }

    /// <summary>字号语义名 → 缩放后的实际值（与 <see cref="CarouselNode"/> 的同名私有实现同款）</summary>
    private static double TokenFont(string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("font", semantic);
        var v = key == null ? null : System.Windows.Application.Current?.TryFindResource(key);
        return v is double d ? d : 11;
    }
}
