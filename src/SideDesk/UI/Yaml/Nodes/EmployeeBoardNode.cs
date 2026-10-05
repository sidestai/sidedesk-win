using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 数字员工卡的**员工网格**宿主自绘节点（[UI-2] #72 Stage 4e 第九批）：按列数决定卡片宽度与头像尺寸，
/// 每张员工卡 = 圆形头像（本地图片，缺失或读失败时用表情 / 首字占位）+ 姓名 +（窄列且无职位时省略职位）
/// + 悬停状态提示（头像、姓名与职位部门、状态点与状态文字、技能摘要、点击提示）。
///
/// <para><b>边界</b>：悬停时**从后端拉最新状态**（网络调用）与点击打开网页属宿主行为 —— 节点把每张卡的
/// 状态点与状态文字经 <see cref="Rows"/> 暴露，宿主在自己的处理器里更新；管理 / 选择 / 列数菜单与
/// 空态提示同样归宿主。</para>
///
/// <para><b>视觉逐项搬自旧实现</b>（<c>CreateEmployeeCard</c> 与 <c>CreateEmployeeStatusTooltip</c>）：
/// 卡片宽度 150/88/60/46/38、外边距 4,4,4,8、头像 48/44/40/36/30 圆形、姓名最大宽 140、
/// 职位最大宽 140、状态点 8px 加右距 6、提示内边距 12,10,12,10、偏移 12/12、鼠标位置弹出。</para>
///
/// <para>文本与背景走 token（<c>text.main</c>/<c>text.muted</c>/<c>accent</c>/<c>bg.dialog</c>/<c>border</c>）；
/// 状态色是三个十六进制字符串（数据侧语义色，token 表无对应名，与旧实现一致）；工具提示头像的圆角
/// 写成「尺寸的一半」而不是字面量（新文件的圆角字面量额度为 0）。</para>
/// </summary>
public sealed class EmployeeBoardNode
{
    private const double TooltipAvatarSize = 36;

    private readonly List<(FrameworkElement Card, Ellipse StatusDot, TextBlock StatusText, DigitalEmployee Employee)> _rows = new();

    private EmployeeBoardNode() { }

    /// <summary>工厂：按列数铺开员工卡（列数越界由数据源钳制，这里再夹一次作纵深防御）。</summary>
    public static UIElement Create(IReadOnlyList<DigitalEmployee> employees, int columns)
    {
        columns = Math.Clamp(columns <= 0 ? 3 : columns, 1, 5);
        var node = new EmployeeBoardNode();
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var emp in employees)
            panel.Children.Add(node.BuildCard(emp, columns));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        return panel;
    }

    /// <summary>卡片原语（宿主 Wire 用）：Card 挂点击与悬停刷新，StatusDot/StatusText 供悬停时更新。</summary>
    public IReadOnlyList<(FrameworkElement Card, Ellipse StatusDot, TextBlock StatusText, DigitalEmployee Employee)> Rows => _rows;

    /// <summary>头像占位文字（模型属性本身已是「表情优先，否则名字首字」）—— 旧实现的同名方法逐字搬来，
    /// 主文件的员工信息对话框也复用它。</summary>
    public static Emoji.Wpf.TextBlock FallbackText(DigitalEmployee emp, double avatarSize) => new()
    {
        Text = emp.AvatarFallback,
        FontSize = avatarSize * 0.42,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>状态 → 颜色（十六进制字符串解析；与旧实现同一组值）</summary>
    public static Color StatusColor(string? status) => (Color)ColorConverter.ConvertFromString(status switch
    {
        "online" => "#22C55E",
        "busy" => "#F59E0B",
        _ => "#9CA3AF"
    });

    private UIElement BuildCard(DigitalEmployee emp, int columns)
    {
        var card = new StackPanel
        {
            Width = columns switch { 1 => 150, 2 => 88, 3 => 60, 4 => 46, _ => 38 },
            Margin = new Thickness(4, 4, 4, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        double avatarSize = columns switch { 1 => 48, 2 => 44, 3 => 40, 4 => 36, _ => 30 };

        var avatarBorder = new Border
        {
            Width = avatarSize,
            Height = avatarSize,
            CornerRadius = new CornerRadius(avatarSize / 2),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTokens.SetBrush(avatarBorder, Border.BackgroundProperty, "accent");

        if (!string.IsNullOrWhiteSpace(emp.AvatarPath) && System.IO.File.Exists(emp.AvatarPath))
        {
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(emp.AvatarPath);
                bmp.EndInit();
                avatarBorder.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
            catch
            {
                avatarBorder.Child = FallbackText(emp, avatarSize);
            }
        }
        else
        {
            avatarBorder.Child = FallbackText(emp, avatarSize);
        }
        card.Children.Add(avatarBorder);

        var nameBlock = new Emoji.Wpf.TextBlock
        {
            Text = emp.Name,
            // 窄列更小一号：旧实现是三元表达式里的裸字面量（非字号档位），沿用
            FontSize = columns >= 4 ? 10 : 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 140
        };
        UiTokens.SetBrush(nameBlock, TextBlock.ForegroundProperty, "text.main");
        card.Children.Add(nameBlock);

        if (columns <= 2 && !string.IsNullOrWhiteSpace(emp.Role))
        {
            var roleBlock = new Emoji.Wpf.TextBlock
            {
                Text = emp.Role,
                FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 140
            };
            UiTokens.SetBrush(roleBlock, TextBlock.ForegroundProperty, "text.muted");
            card.Children.Add(roleBlock);
        }

        var tooltip = BuildStatusTooltip(emp, out var statusDot, out var statusText);
        card.ToolTip = tooltip;

        _rows.Add((card, statusDot, statusText, emp));
        return card;
    }

    private static ToolTip BuildStatusTooltip(DigitalEmployee emp, out Ellipse statusDot, out TextBlock statusText)
    {
        var statusColor = StatusColor(emp.Status);

        var panel = new StackPanel { Margin = new Thickness(2) };

        // 第一行：头像 + 姓名/职位
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        var avatar = new Border
        {
            Width = TooltipAvatarSize,
            Height = TooltipAvatarSize,
            // 圆形：圆角取尺寸的一半（旧实现写死 18，正是该常量的一半）
            CornerRadius = new CornerRadius(TooltipAvatarSize / 2),
            Margin = new Thickness(0, 0, 10, 0)
        };
        UiTokens.SetBrush(avatar, Border.BackgroundProperty, "accent");
        if (!string.IsNullOrWhiteSpace(emp.AvatarPath) && System.IO.File.Exists(emp.AvatarPath))
        {
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(emp.AvatarPath);
                bmp.EndInit();
                avatar.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
            catch { avatar.Child = FallbackText(emp, TooltipAvatarSize); }
        }
        else avatar.Child = FallbackText(emp, TooltipAvatarSize);
        top.Children.Add(avatar);

        var nameCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameBlock = new Emoji.Wpf.TextBlock
        {
            Text = emp.Name,
            FontSize = UiTokens.Font("bodyPlus"),   // 旧实现 FS(14)
            FontWeight = FontWeights.SemiBold
        };
        UiTokens.SetBrush(nameBlock, TextBlock.ForegroundProperty, "text.main");
        nameCol.Children.Add(nameBlock);

        if (!string.IsNullOrWhiteSpace(emp.Role) || !string.IsNullOrWhiteSpace(emp.Department))
        {
            var sub = string.Join(" · ", new[] { emp.Role, emp.Department }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var subBlock = new Emoji.Wpf.TextBlock
            {
                Text = sub,
                FontSize = UiTokens.Font("small"),   // 旧实现写死的 11
                Margin = new Thickness(0, 2, 0, 0)
            };
            UiTokens.SetBrush(subBlock, TextBlock.ForegroundProperty, "text.muted");
            nameCol.Children.Add(subBlock);
        }
        top.Children.Add(nameCol);
        panel.Children.Add(top);

        // 第二行：状态指示（悬停时由宿主从后端实时刷新）
        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };
        statusDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(statusColor),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        statusRow.Children.Add(statusDot);
        statusText = new TextBlock
        {
            Text = emp.StatusText,
            FontSize = UiTokens.Font("smallPlus"),   // 旧实现写死的 12
            Foreground = new SolidColorBrush(statusColor),
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(statusText);
        panel.Children.Add(statusRow);

        // 第三行：技能摘要（如有）
        if (!string.IsNullOrWhiteSpace(emp.Skills))
        {
            var skills = new TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.skills", emp.Skills),
                FontSize = UiTokens.Font("small"),   // 旧实现写死的 11
                Margin = new Thickness(0, 6, 0, 0),
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            UiTokens.SetBrush(skills, TextBlock.ForegroundProperty, "text.muted");
            panel.Children.Add(skills);
        }

        // 提示点击打开详情
        var hint = new TextBlock
        {
            Text = Framework.Lang.T("nativePanel.openBackendHint"),
            FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
            Opacity = 0.7,
            Margin = new Thickness(0, 8, 0, 0)
        };
        UiTokens.SetBrush(hint, TextBlock.ForegroundProperty, "text.muted");
        panel.Children.Add(hint);

        var tooltip = new ToolTip
        {
            Content = panel,
            Padding = new Thickness(12, 10, 12, 10),
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            HorizontalOffset = 12,
            VerticalOffset = 12
        };
        UiTokens.SetBrush(tooltip, Control.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(tooltip, Control.BorderBrushProperty, "border");
        return tooltip;
    }
}
