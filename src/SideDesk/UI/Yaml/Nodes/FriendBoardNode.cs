using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 好友卡的**好友行**宿主自绘节点（[UI-2] #72 Stage 4e 第十二批）：每行 = 圆形头像（首字或表情占位，
/// 真实头像由宿主异步回填）+ 右下角在线状态点 + 昵称 + 状态文字；未选好友时给 46px 的圆加号占位
/// （点击选择好友，行为归宿主）。
///
/// <para><b>边界</b>：节点画行与占位；真实头像的**异步下载/解码**（网络与 base64）与占位的点击
/// 都在宿主 —— 节点把每行的头像 <see cref="Border"/> 经 <see cref="Rows"/> 暴露，宿主在自己的
/// 处理器里回填（与打卡徽标、员工状态点同款「就地更新暴露的子元素」）。</para>
///
/// <para><b>视觉逐项搬自旧实现</b>（<c>BuildFriendListRow</c> / <c>BuildFriendEmptyPlaceholder</c>）：
/// 行外边距 0,4,0,4、头像 30（圆角取半）、状态点 max(10, 尺寸×0.28)（圆角取半、边框 2）、
/// 昵称与头像间距 10、昵称最大宽 170、状态文字上边距 2；占位 46（圆角取半、边框 1.5、上下边距 8）、
/// 「+」字号随卡片字号设置缩放（旧实现是 FS(28)，字号阶梯无 28 档，故沿用该换算而不是取档位）。</para>
///
/// <para>全部颜色与字号走 token（<c>accent</c> / <c>bg.input</c> / <c>text.main</c> / <c>text.muted</c>、
/// <c>bodyPlus</c> / <c>small</c> / <c>tiny</c>）；**状态色**经本批新增的 <c>status.friend*</c> 常量组解析 ——
/// 旧实现里的四个颜色字面量（在主文件的 <c>GetFriendStatusBrush</c>）因此可以整体删除。</para>
/// </summary>
public sealed class FriendBoardNode
{
    private const double AvatarSize = 30;
    private const double PlaceholderSize = 46;

    private readonly List<(FrameworkElement Row, Border Avatar, FriendUser Friend)> _rows = new();

    private FriendBoardNode() { }

    /// <summary>工厂：按好友列表建行；空列表给占位圆（点击选择好友，由宿主接线）。</summary>
    public static UIElement Create(IReadOnlyList<FriendUser> friends)
    {
        var node = new FriendBoardNode();
        var panel = new StackPanel();
        if (friends.Count == 0)
            panel.Children.Add(node.BuildPlaceholder());
        else
            foreach (var f in friends)
                panel.Children.Add(node.BuildRow(f));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows / Placeholder 的位置对应）
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Row 无需接线（旧实现无行点击），Avatar 供宿主异步回填真实头像。</summary>
    public IReadOnlyList<(FrameworkElement Row, Border Avatar, FriendUser Friend)> Rows => _rows;

    /// <summary>空态的圆加号占位（宿主挂点击打开好友选择器）；非空列表时为 null</summary>
    public FrameworkElement? Placeholder { get; private set; }

    /// <summary>在线状态 → 语义色（本批新增的 <c>status.friend*</c> 常量组；旧实现是四个颜色字面量）</summary>
    public static string StatusSemantic(string? status) => status switch
    {
        "online" => "status.friendOnline",
        "away" => "status.friendAway",
        "busy" => "status.friendBusy",
        _ => "status.friendOffline"
    };

    /// <summary>在线状态 → 文案（逐字搬自旧实现的 GetFriendStatusLabel）</summary>
    public static string StatusLabel(string? status) => status switch
    {
        "online" => Framework.Lang.T("common.online"),
        "away" => Framework.Lang.T("common.away"),
        "busy" => Framework.Lang.T("digitalEmployee.busy"),
        _ => Framework.Lang.T("common.offline")
    };

    private UIElement BuildRow(FriendUser f)
    {
        string status = f.IsOnline == 1 ? "online" : "offline";

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 4, 0, 4),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Framework.Lang.T("nativePanel.friendDisplayHint")
        };

        // 圆形头像 + 右下角在线状态点
        var avatarGrid = new Grid
        {
            Width = AvatarSize,
            Height = AvatarSize,
            VerticalAlignment = VerticalAlignment.Center
        };
        var avatarBorder = new Border
        {
            Width = AvatarSize,
            Height = AvatarSize,
            CornerRadius = new CornerRadius(AvatarSize / 2)
        };
        UiTokens.SetBrush(avatarBorder, Border.BackgroundProperty, "accent");
        if (string.IsNullOrWhiteSpace(f.NickName))
        {
            // 无昵称时不再用 emoji 占位，改画矢量人形（红线 10 / issue #252）
            var person = SideDesk.Controls.UiIcons.Create("person", AvatarSize * 0.62, "text.onAccent");
            person.HorizontalAlignment = HorizontalAlignment.Center;
            person.VerticalAlignment = VerticalAlignment.Center;
            avatarBorder.Child = person;
        }
        else
        {
            avatarBorder.Child = new Emoji.Wpf.TextBlock
            {
                Text = f.NickName.Substring(0, 1),
                Foreground = Brushes.White,
                FontSize = AvatarSize * 0.42,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        avatarGrid.Children.Add(avatarBorder);

        double dotSize = Math.Max(10, AvatarSize * 0.28);
        var dot = new Border
        {
            Width = dotSize,
            Height = dotSize,
            CornerRadius = new CornerRadius(dotSize / 2),
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            ToolTip = StatusLabel(status)
        };
        UiTokens.SetBrush(dot, Border.BackgroundProperty, StatusSemantic(status));
        UiTokens.SetBrush(dot, Border.BorderBrushProperty, "bg.input");
        avatarGrid.Children.Add(dot);
        row.Children.Add(avatarGrid);

        // 昵称 + 在线状态
        var col = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        var nameBlock = new Emoji.Wpf.TextBlock
        {
            Text = string.IsNullOrWhiteSpace(f.NickName) ? f.UserName : f.NickName,
            FontSize = UiTokens.Font("bodyPlus"),   // 旧实现 FS(14)
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 170
        };
        UiTokens.SetBrush(nameBlock, TextBlock.ForegroundProperty, "text.main");
        col.Children.Add(nameBlock);

        var statusBlock = new Emoji.Wpf.TextBlock
        {
            Text = StatusLabel(status),
            FontSize = UiTokens.Font("small"),   // 旧实现写死的 11
            Margin = new Thickness(0, 2, 0, 0)
        };
        UiTokens.SetBrush(statusBlock, TextBlock.ForegroundProperty, "text.muted");
        col.Children.Add(statusBlock);
        row.Children.Add(col);

        _rows.Add((row, avatarBorder, f));
        return row;
    }

    private UIElement BuildPlaceholder()
    {
        var circle = new Border
        {
            Width = PlaceholderSize,
            Height = PlaceholderSize,
            CornerRadius = new CornerRadius(PlaceholderSize / 2),
            BorderThickness = new Thickness(1.5),
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Framework.Lang.T("nativePanel.clickToSelectFriends"),
            Margin = new Thickness(0, 8, 0, 8)
        };
        UiTokens.SetBrush(circle, Border.BorderBrushProperty, "text.muted");
        var plus = new TextBlock
        {
            Text = "+",
            // 旧实现 FS(28)；字号阶梯无 28 档，按"随卡片字号缩放"的同一换算保留（不是字面量）
            FontSize = Framework.AppSettings.Instance.FS(28),
            FontWeight = FontWeights.Light,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.SetBrush(plus, TextBlock.ForegroundProperty, "text.muted");
        circle.Child = plus;

        Placeholder = circle;
        return circle;
    }
}
