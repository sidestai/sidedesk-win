using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;   // UniformGrid
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 打卡卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第八批，首个**网格形制**节点）。钉住：
/// ① 网格列数；② 位置契约 <c>Rows[i] ↔ 第 i 条</c>；③ 四种样式的构图差异（仅文字内联徽标 /
/// 其余样式右上角叠加）；④ 徽标内容为当日计数、整卡提示同步；⑤ 数据色解析与透明度派生（纯函数）；
/// ⑥ 真卡片端到端渲染。
/// </summary>
public class CheckInBoardNodeTests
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

    private static CheckInItem Item(string text, string icon = "", string color = "#4A90D9", int count = 0)
    {
        var ci = new CheckInItem { Text = text, Icon = icon, Color = color };
        ci.EnsureTodayCount();
        for (var i = 0; i < count; i++) ci.Count++;
        return ci;
    }

    private static StackPanel PanelOf(UIElement el) => (StackPanel)el;

    private static CheckInBoardNode BoardOf(UIElement el) => (CheckInBoardNode)((FrameworkElement)el).Tag;

    private static UniformGrid GridOf(CheckInBoardNode board, UIElement el) =>
        (UniformGrid)((StackPanel)el).Children[0];

    [Fact]
    public void 网格列数随面板设置_且位置契约成立()
    {
        Sta(() =>
        {
            var items = new List<CheckInItem> { Item("A"), Item("B"), Item("C") };
            var el = CheckInBoardNode.Create(items, columns: 2, style: "IconTextVertical");
            var board = BoardOf(el);

            Assert.Equal(3, board.Rows.Count);
            var grid = GridOf(board, el);
            Assert.Equal(2, grid.Columns);
            for (var i = 0; i < 3; i++) Assert.Same(grid.Children[i], board.Rows[i].Overlay);

            // 列数越界被钳到 1~4
            var el2 = CheckInBoardNode.Create(items, columns: 9, style: "IconTextVertical");
            Assert.Equal(4, GridOf(BoardOf(el2), el2).Columns);
            var el3 = CheckInBoardNode.Create(items, columns: 0, style: "IconTextVertical");
            Assert.Equal(1, GridOf(BoardOf(el3), el3).Columns);
        });
    }

    [Fact]
    public void 仅文字样式_文字与徽标同行_其余样式徽标右上角叠加()
    {
        Sta(() =>
        {
            // 仅文字：overlay 只含卡片；卡片内容是 2 列 Grid，第 1 列文字、第 2 列徽标
            var el = CheckInBoardNode.Create(new List<CheckInItem> { Item("冥想", count: 3) }, 1, "TextOnly");
            var board = BoardOf(el);
            var overlay = (Grid)board.Rows[0].Overlay;
            Assert.Single(overlay.Children);
            var card = Assert.IsType<Border>(overlay.Children[0]);
            var row = Assert.IsType<Grid>(card.Child);
            Assert.Equal(2, row.Children.Count);
            Assert.Equal(0d, ((Border)card).MinHeight);   // 仅文字样式取消最小高
            Assert.Equal("3", board.Rows[0].BadgeText.Text);
            Assert.Equal(Lang.TF("nativePanel.checkInTodayCount", 3), overlay.ToolTip);

            // 竖排（缺省）：overlay = 卡片 + 叠加徽标；卡片内容是竖排 StackPanel（图标 + 文字）
            var el2 = CheckInBoardNode.Create(new List<CheckInItem> { Item("冥想", icon: "🧘") }, 1, "IconTextVertical");
            var board2 = BoardOf(el2);
            var overlay2 = (Grid)board2.Rows[0].Overlay;
            Assert.Equal(2, overlay2.Children.Count);
            Assert.IsType<Border>(overlay2.Children[0]);
            var badge = Assert.IsType<Border>(overlay2.Children[1]);
            Assert.Equal(HorizontalAlignment.Right, badge.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Top, badge.VerticalAlignment);
            var content = Assert.IsType<StackPanel>(((Border)overlay2.Children[0]).Child);
            Assert.Equal(Orientation.Vertical, content.Orientation);
            Assert.Equal(2, content.Children.Count);   // 图标 + 文字

            // 仅图标：只有图标，没有文字
            var el3 = CheckInBoardNode.Create(new List<CheckInItem> { Item("冥想", icon: "🧘") }, 1, "IconOnly");
            var content3 = Assert.IsType<StackPanel>(
                ((Border)((Grid)BoardOf(el3).Rows[0].Overlay).Children[0]).Child);
            Assert.Single(content3.Children);
            Assert.IsType<Emoji.Wpf.TextBlock>(content3.Children[0]);

            // 横排：图标与文字水平排列
            var el4 = CheckInBoardNode.Create(new List<CheckInItem> { Item("冥想", icon: "🧘") }, 1, "IconTextHorizontal");
            var content4 = Assert.IsType<StackPanel>(
                ((Border)((Grid)BoardOf(el4).Rows[0].Overlay).Children[0]).Child);
            Assert.Equal(Orientation.Horizontal, content4.Orientation);
        });
    }

    [Fact]
    public void 数据色解析与透明度派生_纯函数()
    {
        Assert.Equal(Color.FromRgb(0x4A, 0x90, 0xD9), CheckInBoardNode.ParseColor("#4A90D9"));
        // 空/非法输入走同一条回退路径（回退色是主题强调色；无主题时为全透明 —— 不断言具体值，免得绑环境）
        Assert.Equal(CheckInBoardNode.ParseColor(""), CheckInBoardNode.ParseColor("不是颜色"));

        var brush = CheckInBoardNode.WithAlpha(Color.FromRgb(10, 20, 30), 0.5);
        // 透明度按**截断**写入（(byte)(0.5 * 255) = 127）—— 与旧实现的 WithAlpha 逐字一致，不四舍五入
        Assert.Equal(127, brush.Color.A);
        Assert.Equal(Color.FromRgb(10, 20, 30), Color.FromRgb(brush.Color.R, brush.Color.G, brush.Color.B));
    }

    [Fact]
    public void 数据源_给出钳制后的列数与缺省样式()
    {
        var item = new PanelItem { CheckInColumns = 0, CheckInStyle = "" };
        var src = new CheckInSource(item);
        Assert.True(src.TryGet("ci.columnCount", out var cols) && (string)cols! == "1");
        Assert.True(src.TryGet("ci.buttonStyle", out var style) && (string)style! == "IconTextVertical");
        Assert.True(src.TryGet("ci.items", out var items));
        Assert.IsAssignableFrom<IReadOnlyList<CheckInItem>>(items);
        Assert.False(src.TryGet("ci.nope", out _));

        item.CheckInColumns = 7;
        item.CheckInStyle = "TextOnly";
        Assert.True(src.TryGet("ci.columnCount", out var c2) && (string)c2! == "4");
        Assert.True(src.TryGet("ci.buttonStyle", out var s2) && (string)s2! == "TextOnly");
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var item = new PanelItem
            {
                CheckInColumns = 2,
                CheckInItems = new List<CheckInItem> { Item("冥想"), Item("阅读") },
            };
            var src = new CheckInSource(item);
            var view = UiCardHost.Build("checkin", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var panel = Assert.IsType<StackPanel>(view!.Element);
            var board = Assert.IsType<CheckInBoardNode>(panel.Tag);
            Assert.Equal(2, board.Rows.Count);
            Assert.Equal(2, GridOf(board, view.Element).Columns);
            Assert.Equal(Lang.T("common.checkIn"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
