using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 好友卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第十二批）。钉住：① 行结构（30px 头像 + 右下角状态点
/// + 昵称 + 状态文字）与位置契约；② 状态点的尺寸与**语义色**（走上一批新增的 <c>status.friend*</c> 常量组）；
/// ③ 空列表的 46px 圆加号占位（含「+」字号随卡片字号设置缩放）与「非空时没有占位」；
/// ④ <c>StatusSemantic</c>/<c>StatusLabel</c> 两个纯函数；⑤ 数据源直通；⑥ 真卡片端到端（两态）。
/// </summary>
public class FriendBoardNodeTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    private static FriendUser Friend(string nick, int online, string avatar = "")
        => new() { UserId = "u-" + nick, NickName = nick, IsOnline = online, Avatar = avatar };

    private static PanelOfResult PanelOf(UIElement el) => new((StackPanel)el, (FriendBoardNode)((FrameworkElement)el).Tag);

    private sealed record PanelOfResult(StackPanel Panel, FriendBoardNode Node);

    [Fact]
    public void 行结构_头像与状态点与昵称与状态文字()
    {
        Sta(() =>
        {
            var friends = new List<FriendUser> { Friend("王小明", online: 1), Friend("离线人", online: 0) };
            var (panel, board) = PanelOf(FriendBoardNode.Create(friends));

            Assert.Equal(2, board.Rows.Count);
            Assert.Null(board.Placeholder);                    // 非空列表没有占位
            for (var i = 0; i < 2; i++) Assert.Same(panel.Children[i], board.Rows[i].Row);

            // 第一行：头像格（Grid）= 头像 Border(30) + 状态点 Border
            var row = Assert.IsType<StackPanel>(panel.Children[0]);
            Assert.Equal(Orientation.Horizontal, row.Orientation);
            Assert.Equal(new Thickness(0, 4, 0, 4), row.Margin);

            var avatarGrid = Assert.IsType<Grid>(row.Children[0]);
            Assert.Equal(30d, avatarGrid.Width);
            var avatar = Assert.IsType<Border>(avatarGrid.Children[0]);
            Assert.Equal(30d, avatar.Width);
            Assert.Equal(15d, avatar.CornerRadius.TopLeft);    // 圆角取半
            Assert.Equal("王", Assert.IsType<Emoji.Wpf.TextBlock>(avatar.Child).Text);   // 昵称首字占位

            var dot = Assert.IsType<Border>(avatarGrid.Children[1]);
            Assert.Equal(Math.Max(10, 30 * 0.28), dot.Width, 3);
            Assert.Equal(dot.Width / 2, dot.CornerRadius.TopLeft, 3);
            Assert.Equal(2d, dot.BorderThickness.Left, 3);
            Assert.Equal(Lang.T("common.online"), dot.ToolTip);

            // 第二行：昵称 + 状态文字
            var col = Assert.IsType<StackPanel>(row.Children[1]);
            Assert.Equal(10d, col.Margin.Left);
            Assert.Equal("王小明", col.Children.Cast<Emoji.Wpf.TextBlock>().First().Text);
            Assert.Equal(Lang.T("common.online"), col.Children.Cast<Emoji.Wpf.TextBlock>().Last().Text);

            Assert.Same(friends[0], board.Rows[0].Friend);
            Assert.Same(avatar, board.Rows[0].Avatar);          // 宿主异步回填真实头像的目标
        });
    }

    [Fact]
    public void 状态点_走status常量组的语义色()
    {
        Sta(() =>
        {
            var (_, board) = PanelOf(FriendBoardNode.Create(new List<FriendUser> { Friend("甲", 1) }));
            var dot = (Border)((Grid)((StackPanel)board.Rows[0].Row).Children[0]).Children[1];

            // 语义名到资源键的映射（本批新增的常量组），且已挂资源引用（不是硬编码画刷）
            Assert.Equal("BrushStatusFriendOnline", UiCardHost.Registries.ResourceKey("brush", "status.friendOnline"));
            Assert.IsNotType<SolidColorBrush>(dot.ReadLocalValue(Border.BackgroundProperty));
        });
    }

    [Fact]
    public void 空态_46px圆加号占位_且字号随卡片字号缩放()
    {
        Sta(() =>
        {
            var (panel, board) = PanelOf(FriendBoardNode.Create(new List<FriendUser>()));

            Assert.Empty(board.Rows);
            Assert.NotNull(board.Placeholder);
            Assert.Same(panel.Children[0], board.Placeholder);

            var circle = Assert.IsType<Border>(board.Placeholder);
            Assert.Equal(46d, circle.Width);
            Assert.Equal(23d, circle.CornerRadius.TopLeft);   // 圆角取半
            Assert.Equal(1.5d, circle.BorderThickness.Left, 3);
            Assert.Equal(Lang.T("nativePanel.clickToSelectFriends"), circle.ToolTip);
            Assert.Same(Brushes.Transparent, circle.Background);

            var plus = Assert.IsType<TextBlock>(circle.Child);
            Assert.Equal("+", plus.Text);
            // 旧实现 FS(28)：字号阶梯无 28 档，按"随卡片字号缩放"的同一换算保留
            Assert.Equal(Framework.AppSettings.Instance.FS(28), plus.FontSize, 3);
        });
    }

    [Fact]
    public void 状态纯函数_语义与文案()
    {
        Assert.Equal("status.friendOnline", FriendBoardNode.StatusSemantic("online"));
        Assert.Equal("status.friendAway", FriendBoardNode.StatusSemantic("away"));
        Assert.Equal("status.friendBusy", FriendBoardNode.StatusSemantic("busy"));
        Assert.Equal("status.friendOffline", FriendBoardNode.StatusSemantic("offline"));
        Assert.Equal("status.friendOffline", FriendBoardNode.StatusSemantic("未知态"));

        Assert.Equal(Lang.T("common.online"), FriendBoardNode.StatusLabel("online"));
        Assert.Equal(Lang.T("common.away"), FriendBoardNode.StatusLabel("away"));
        Assert.Equal(Lang.T("digitalEmployee.busy"), FriendBoardNode.StatusLabel("busy"));
        Assert.Equal(Lang.T("common.offline"), FriendBoardNode.StatusLabel("未知态"));
    }

    [Fact]
    public void 数据源_展示列表直通()
    {
        var shown = new List<FriendUser> { Friend("甲", 1) };
        var src = new FriendSource(shown);

        Assert.True(src.TryGet("fr.items", out var v));
        Assert.Same(shown, v);                     // 直通：同一实例
        Assert.False(src.TryGet("fr.nope", out _));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出两态()
    {
        Sta(() =>
        {
            // 空列表 → 占位
            var empty = UiCardHost.Build("friend", new FriendSource(new List<FriendUser>()), null, out var r1);
            Assert.True(empty != null, $"空态卡片没通过校验或渲染：{r1}");
            var emptyPanel = Assert.IsType<StackPanel>(empty!.Element);
            var emptyBoard = Assert.IsType<FriendBoardNode>(emptyPanel.Tag);
            Assert.NotNull(emptyBoard.Placeholder);
            Assert.Equal(Lang.T("common.friends"), UiCardHost.ResolveTitle(empty.Document, new FriendSource(new List<FriendUser>())));

            // 有好友 → 行
            var shown = new List<FriendUser> { Friend("甲", 1), Friend("乙", 0) };
            var view = UiCardHost.Build("friend", new FriendSource(shown), null, out var r2);
            Assert.True(view != null, r2);
            var board = Assert.IsType<FriendBoardNode>(((StackPanel)view!.Element).Tag);
            Assert.Equal(2, board.Rows.Count);
            Assert.Null(board.Placeholder);
        });
    }
}
