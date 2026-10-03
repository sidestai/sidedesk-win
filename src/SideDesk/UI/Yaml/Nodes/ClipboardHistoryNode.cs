using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 剪贴板**历史**列表的宿主自绘节点（[UI-2] #72 Stage 4e 第七批）：22px 行 / 内容类型图标
/// （字形与颜色都由服务给）/ 悬停才显形的复制钮 / 按类型截断的预览（文本类型先取首行再截 30 字）。
///
/// <para><b>与收藏卡的差别</b>：数据来自 <see cref="ClipboardService"/> 的**全局历史**（与 MCP / AI 工具
/// 共享同一份），变化由服务事件驱动宿主**原地重建**（<see cref="Rebuild"/>）而不是整卡重绘 ——
/// 剪贴板复制很频繁，全量重绘整块面板代价不成比例。这也是 <c>PomodoroTimerNode.Update</c> 的同款形态：
/// 节点持有自己的容器，宿主喂数据。</para>
///
/// <para><b>边界</b>：复制到剪贴板、从历史删除（右键菜单）、拖拽到收藏卡（超过系统拖拽阈值发起
/// <c>DragDrop</c>）以及服务订阅全在宿主；节点只管「怎么把一条记录画成一行」。</para>
/// </summary>
public sealed class ClipboardHistoryNode
{
    private readonly StackPanel _panel;
    private readonly List<(FrameworkElement Row, Button Copy, ClipboardEntry Entry)> _rows = new();

    private ClipboardHistoryNode(StackPanel panel) => _panel = panel;

    /// <summary>工厂：建容器并挂空态。</summary>
    public static UIElement Create()
    {
        var panel = new StackPanel();
        var node = new ClipboardHistoryNode(panel);
        panel.Tag = node;   // 宿主取回实例（Rebuild 与 Rows 的位置对应）
        node.Rebuild(Array.Empty<ClipboardEntry>());
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Row 挂点击/拖拽/右键菜单，Copy 挂复制，Entry 是该行的数据对象。</summary>
    public IReadOnlyList<(FrameworkElement Row, Button Copy, ClipboardEntry Entry)> Rows => _rows;

    /// <summary>
    /// 原地重建（服务事件驱动）：清空后按当前历史重建行；空列表时给空态提示。
    /// <paramref name="entries"/> 的顺序即行顺序，宿主按同一顺序接线。
    /// </summary>
    public void Rebuild(IReadOnlyList<ClipboardEntry> entries)
    {
        _panel.Children.Clear();
        _rows.Clear();

        if (entries.Count == 0)
        {
            var tip = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.noRecordsContentAppears"),
                FontSize = UiTokens.Font("tiny"),
                Margin = new Thickness(4)
            };
            UiTokens.SetBrush(tip, TextBlock.ForegroundProperty, "text.muted");
            _panel.Children.Add(tip);
            return;
        }

        foreach (var entry in entries)
            _panel.Children.Add(BuildRow(entry));
    }

    /// <summary>
    /// 预览文本：文本类型先取首行（超出补省略号），再统一截到 30 字（超出补省略号）——
    /// 逐字搬自旧实现，单独成纯函数供测试。
    /// </summary>
    public static string DisplayText(ClipboardEntry entry)
    {
        var text = entry.Text ?? "";
        if (entry.ContentType == ClipboardContentType.Text)
        {
            int newline = text.IndexOfAny(new[] { '\n', '\r' });
            if (newline >= 0) text = text.Substring(0, newline) + "…";
        }
        if (text.Length > 30) text = text.Substring(0, 30) + "…";
        return text;
    }

    private UIElement BuildRow(ClipboardEntry entry)
    {
        var row = new DockPanel
        {
            Margin = new Thickness(3, 1, 3, 1),
            Cursor = Cursors.Hand,
            Height = 22
        };

        // 内容类型图标：字形与颜色都来自服务（数据侧决定，不进 token 表）
        var iconText = new Emoji.Wpf.TextBlock
        {
            Text = ClipboardService.GetContentTypeIcon(entry.ContentType),
            FontSize = UiTokens.Font("smallPlus"),
            Foreground = ClipboardService.GetContentTypeColor(entry.ContentType),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = entry.Time.ToString("HH:mm:ss")
        };
        DockPanel.SetDock(iconText, Dock.Left);
        row.Children.Add(iconText);

        // 复制按钮（悬停才显形）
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
            FontSize = UiTokens.Font("smallPlus")
        };
        UiTokens.SetBrush(copyBtn, Control.ForegroundProperty, "text.muted");
        DockPanel.SetDock(copyBtn, Dock.Right);
        row.Children.Add(copyBtn);

        row.MouseEnter += (_, _) => copyBtn.Visibility = Visibility.Visible;
        row.MouseLeave += (_, _) => copyBtn.Visibility = Visibility.Collapsed;

        // 文本内容
        var textBlock = new Emoji.Wpf.TextBlock
        {
            Text = DisplayText(entry),
            FontSize = UiTokens.Font("small"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = (entry.Text ?? "").Length > 200
                ? entry.Text!.Substring(0, 200) + "..."
                : entry.Text
        };
        UiTokens.SetBrush(textBlock, TextBlock.ForegroundProperty, "text.main");
        row.Children.Add(textBlock);

        _rows.Add((row, copyBtn, entry));
        return row;
    }
}
