using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // UniformGrid
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 打卡卡的**按钮网格**宿主自绘节点（[UI-2] #72 Stage 4e 第八批）：按列数铺开的打卡按钮 ——
/// 圆角卡（底色/描边由数据色派生）/ 四种样式（仅文字 · 仅图标 · 图标文字竖排 · 横排）/
/// 当日计数徽标（仅文字样式内联到文字末尾，其余样式右上角叠加）/ 整卡悬停提示。
///
/// <para><b>边界</b>：打卡（计数 +1、镜像写「每日活跃」、持久化）、编辑/删除对话框、列数与样式菜单、
/// 空态提示全在宿主；节点只管「把一条打卡画成一个按钮」，并按 <see cref="Rows"/> 的位置契约把
/// 按钮、徽标文本交给宿主 —— 点击后**原地刷新徽标**（旧实现如此：避免整面板重绘造成闪烁）。</para>
///
/// <para><b>视觉逐项搬自旧实现</b>（<c>NativeModePanel.CheckIn.BuildCheckInButton</c>）：圆角 8、
/// 外边距 3、内边距 6,8,6,8、最小高 56（仅文字样式改 0 与 6,4,6,4）/ 描边与底色是数据色的
/// 14%/55% 透明度 / 徽标最小宽 18、高 18、圆角=高度一半（胶囊）、内边距 4,0,4,0、加粗白字 /
/// 图标 18（横排）或 20（竖排）、横排右边距 5 / 文字最大高 30。</para>
///
/// <para>字号与文字色走 token（<c>tiny</c>/<c>small</c>/<c>body</c> 与 <c>text.main</c>，值分别等于
/// 旧实现的 FS(10)/FS(11)/FS(13) 与主题主文字色）；数据色与白色徽标不走 token（数据侧决定）。</para>
/// </summary>
public sealed class CheckInBoardNode
{
    private const double BadgeSize = 18;
    private const double CardRadius = 8;

    private readonly List<(FrameworkElement Overlay, TextBlock BadgeText, CheckInItem Item)> _rows = new();
    private UniformGrid? _grid;

    private CheckInBoardNode() { }

    /// <summary>
    /// 工厂：按打卡项建网格。<paramref name="columns"/> 由宿主钳到 1~4，<paramref name="style"/>
    /// 取四种样式之一（缺省 IconTextVertical）。
    /// </summary>
    public static UIElement Create(IReadOnlyList<CheckInItem> items, int columns, string style)
    {
        var node = new CheckInBoardNode();
        var panel = new StackPanel();
        var grid = new UniformGrid { Columns = Math.Clamp(columns, 1, 4) };
        foreach (var ci in items)
            grid.Children.Add(node.BuildButton(ci, style));
        panel.Children.Add(grid);
        node._grid = grid;
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        return panel;
    }

    /// <summary>按钮原语（宿主 Wire 用）：Overlay 挂点击与右键菜单，BadgeText 供打卡后原地刷新。</summary>
    public IReadOnlyList<(FrameworkElement Overlay, TextBlock BadgeText, CheckInItem Item)> Rows => _rows;

    /// <summary>按钮网格（宿主 Wire 用）：网格孩子[i] ↔ items[i]，长按拖拽调序挂在它上面。
    /// 名字不叫 <c>Grid</c> —— 那会在本文件里盖掉 <c>System.Windows.Controls.Grid</c> 类型名（SetColumn 就找不着了）。</summary>
    public UniformGrid? ButtonGrid => _grid;

    /// <summary>
    /// 数据色（hex）→ 画刷；解析失败回落**主题强调色**，取不到主题（如测试宿主）时回落全透明。
    ///
    /// <para>⚠️ 与旧实现的一处**有意差异**：旧实现解析失败时回落到一个固定的蓝色字面量
    /// （新文件的主题耦合额度为 0，颜色字面量会当场判红）。改为回落语义色后，坏数据的显示
    /// 跟随主题而不是固定蓝 —— 该分支只在存储色被写坏时才走到（模型默认色合法）。</para>
    /// </summary>
    public static Color ParseColor(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex)) return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch { }
        var key = UiCardHost.Registries.ResourceKey("brush", "accent");
        if (key != null && System.Windows.Application.Current?.TryFindResource(key) is SolidColorBrush b)
            return b.Color;
        return new Color();
    }

    /// <summary>数据色 → 指定透明度的画刷（旧实现 WithAlpha）</summary>
    public static SolidColorBrush WithAlpha(Color c, double alpha) =>
        new(Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B));

    private UIElement BuildButton(CheckInItem ci, string style)
    {
        var color = ParseColor(ci.Color);

        var card = new Border
        {
            CornerRadius = Services.ThemeTokens.Radius(CardRadius),
            Background = WithAlpha(color, 0.14),
            BorderBrush = WithAlpha(color, 0.55),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(3),
            Padding = new Thickness(6, 8, 6, 8),
            Cursor = Cursors.Hand,
            MinHeight = 56
        };

        // 按样式决定图标/文字显隐与排列方向（计数徽标在所有样式下都保留）
        bool textOnly = style == "TextOnly";
        bool showIcon = !textOnly;
        bool showText = style != "IconOnly";
        bool horizontal = style == "IconTextHorizontal";

        // 计数徽标（始终显示当日计数）：仅文字样式内联到文字末尾同一行，其余样式右上角叠加
        var badgeText = new TextBlock
        {
            Text = ci.TodayCount().ToString(),
            FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new Border
        {
            Background = new SolidColorBrush(color),
            // 胶囊：圆角取高度的一半（旧实现写死 9 —— 正好是本常量的一半）
            CornerRadius = new CornerRadius(BadgeSize / 2),
            MinWidth = BadgeSize,
            Height = BadgeSize,
            Padding = new Thickness(4, 0, 4, 0),
            Child = badgeText
        };

        var overlay = new Grid { Margin = new Thickness(0) };

        if (textOnly)
        {
            // 仅文字：文字与计数同一行，数字排在末尾（不换行、更省空间）
            card.MinHeight = 0;
            card.Padding = new Thickness(6, 4, 6, 4);

            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new TextBlock
            {
                Text = string.IsNullOrEmpty(ci.Text) ? Framework.Lang.T("common.checkIn") : ci.Text,
                FontSize = UiTokens.Font("body"),   // 旧实现 FS(13)
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Left,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 6, 0)
            };
            UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");
            Grid.SetColumn(text, 0);
            row.Children.Add(text);

            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);

            card.Child = row;
            overlay.Children.Add(card);
        }
        else
        {
            var content = new StackPanel
            {
                Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (showIcon && !string.IsNullOrEmpty(ci.Icon))
            {
                content.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = ci.Icon,
                    // 图标字号旧实现是裸字面量（18 横排 / 20 竖排），沿用——它是图标尺寸而非文本档位
                    FontSize = horizontal ? 18 : 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = horizontal ? new Thickness(0, 0, 5, 0) : new Thickness(0, 0, 0, 2)
                });
            }
            if (showText)
            {
                var text = new TextBlock
                {
                    Text = string.IsNullOrEmpty(ci.Text) ? Framework.Lang.T("common.checkIn") : ci.Text,
                    FontSize = UiTokens.Font("small"),   // 旧实现 FS(11)
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = horizontal ? TextAlignment.Left : TextAlignment.Center,
                    TextWrapping = horizontal ? TextWrapping.NoWrap : TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxHeight = 30
                };
                UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");
                content.Children.Add(text);
            }
            card.Child = content;

            // 计数徽标右上角叠加
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.Margin = new Thickness(0, 4, 4, 0);

            overlay.Children.Add(card);
            overlay.Children.Add(badge);
        }

        overlay.ToolTip = Framework.Lang.TF("nativePanel.checkInTodayCount", ci.TodayCount());
        _rows.Add((overlay, badgeText, ci));
        return overlay;
    }
}
