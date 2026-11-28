using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 数字员工卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第九批，第二个网格形制节点）。钉住：
/// ① 列数决定卡片宽度与头像尺寸（含越界钳制）；② 头像占位文字（模型属性：表情优先、否则首字）；
/// ③ 状态色三路；④ 悬停提示的三段内容与「状态点 + 状态文字经 Rows 暴露给宿主刷新」这一契约；
/// ⑤ 职位仅在窄列显示；⑥ 真卡片端到端渲染。
/// </summary>
public class EmployeeBoardNodeTests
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

    private static DigitalEmployee Emp(string name, string role = "", string status = "online",
        string emoji = "", string skills = "")
        => new() { Name = name, Role = role, Status = status, Emoji = emoji, Skills = skills };

    private static WrapPanel PanelOf(UIElement el) => (WrapPanel)el;

    private static EmployeeBoardNode BoardOf(UIElement el) => (EmployeeBoardNode)((FrameworkElement)el).Tag;

    [Fact]
    public void 列数决定宽度与头像尺寸_并钳制在1到5()
    {
        Sta(() =>
        {
            var emps = new List<DigitalEmployee> { Emp("甲") };

            // 3 列（缺省）：宽 60、头像 40
            var el = EmployeeBoardNode.Create(emps, 3);
            var card = (StackPanel)PanelOf(el).Children[0];
            Assert.Equal(60d, card.Width);
            Assert.Equal(40d, Assert.IsType<Border>(card.Children[0]).Width);

            // 1 列：宽 150、头像 48
            var el1 = EmployeeBoardNode.Create(emps, 1);
            var card1 = (StackPanel)PanelOf(el1).Children[0];
            Assert.Equal(150d, card1.Width);
            Assert.Equal(48d, Assert.IsType<Border>(card1.Children[0]).Width);

            // 越界钳制：0 → 3 列；9 → 5 列
            Assert.Equal(60d, ((StackPanel)PanelOf(EmployeeBoardNode.Create(emps, 0)).Children[0]).Width);
            Assert.Equal(38d, ((StackPanel)PanelOf(EmployeeBoardNode.Create(emps, 9)).Children[0]).Width);
        });
    }

    [Fact]
    public void 头像占位文字_表情优先否则首字_且随头像尺寸缩放()
    {
        // 构造的是 WPF 控件（Emoji.Wpf.TextBlock）——必须在 STA 线程上跑
        Sta(() =>
        {
            var withEmoji = EmployeeBoardNode.FallbackText(Emp("甲", emoji: "🤖"), 40);
            Assert.Equal("🤖", withEmoji.Text);
            Assert.Equal(40 * 0.42, withEmoji.FontSize, 3);

            var withoutEmoji = EmployeeBoardNode.FallbackText(Emp("王小明"), 30);
            Assert.Equal("王", withoutEmoji.Text);   // 模型属性：表情空则名字首字
            Assert.Equal(30 * 0.42, withoutEmoji.FontSize, 3);
        });
    }

    [Fact]
    public void 状态色三路_在线与忙碌与其余()
    {
        Assert.Equal((Color)ColorConverter.ConvertFromString("#22C55E"), EmployeeBoardNode.StatusColor("online"));
        Assert.Equal((Color)ColorConverter.ConvertFromString("#F59E0B"), EmployeeBoardNode.StatusColor("busy"));
        Assert.Equal((Color)ColorConverter.ConvertFromString("#9CA3AF"), EmployeeBoardNode.StatusColor("offline"));
        Assert.Equal((Color)ColorConverter.ConvertFromString("#9CA3AF"), EmployeeBoardNode.StatusColor("未知态"));
    }

    [Fact]
    public void 行契约_状态点与状态文字经Rows暴露给宿主刷新()
    {
        Sta(() =>
        {
            var emps = new List<DigitalEmployee> { Emp("甲", status: "busy") };
            var el = EmployeeBoardNode.Create(emps, 3);
            var board = BoardOf(el);

            Assert.Single(board.Rows);
            var (card, dot, text, emp) = board.Rows[0];
            Assert.Same(PanelOf(el).Children[0], card);
            Assert.Same(emps[0], emp);

            // 初始状态来自模型：点色与文字色为 busy 色，文字为模型 StatusText
            Assert.Equal(EmployeeBoardNode.StatusColor("busy"), ((SolidColorBrush)dot.Fill).Color);
            Assert.Equal(Lang.T("digitalEmployee.busy"), text.Text);
            Assert.Equal(8d, dot.Width);
            Assert.Equal(EmployeeBoardNode.StatusColor("busy"), ((SolidColorBrush)text.Foreground).Color);

            // 宿主悬停刷新时改的就是这两个元素（这里模拟回填，确认契约可用）
            var online = EmployeeBoardNode.StatusColor("online");
            dot.Fill = new SolidColorBrush(online);
            text.Text = Lang.T("common.online");
            text.Foreground = new SolidColorBrush(online);
            Assert.Equal(online, ((SolidColorBrush)dot.Fill).Color);
            Assert.Equal(Lang.T("common.online"), text.Text);
        });
    }

    [Fact]
    public void 悬停提示_三段内容与状态行()
    {
        Sta(() =>
        {
            var emps = new List<DigitalEmployee>
            {
                new() { Name = "甲", Role = "客服", Department = "售前", Status = "online", Skills = "话术 · 排障" },
            };
            var board = BoardOf(EmployeeBoardNode.Create(emps, 3));
            var tooltip = Assert.IsType<ToolTip>(board.Rows[0].Card.ToolTip);
            var root = Assert.IsType<StackPanel>(tooltip.Content);

            // 第一行：头像 + 姓名列（姓名 + 「职位 · 部门」）
            var top = Assert.IsType<StackPanel>(root.Children[0]);
            var nameCol = Assert.IsType<StackPanel>(top.Children[1]);
            var texts = nameCol.Children.Cast<Emoji.Wpf.TextBlock>().Select(t => t.Text).ToList();
            Assert.Equal("甲", texts[0]);
            Assert.Equal("客服 · 售前", texts[1]);

            // 第二行：状态行（点 + 文字）
            var statusRow = Assert.IsType<StackPanel>(root.Children[1]);
            Assert.Equal(2, statusRow.Children.Count);
            Assert.IsType<Ellipse>(statusRow.Children[0]);

            // 第三行：技能摘要；第四行：点击提示（根下还挂着两个 StackPanel，故用 OfType 过滤）
            Assert.Contains(root.Children.OfType<TextBlock>(), t => t.Text.Contains("话术 · 排障"));
            Assert.Contains(root.Children.OfType<TextBlock>(), t => t.Text == Lang.T("nativePanel.openBackendHint"));
        });
    }

    [Fact]
    public void 职位仅在窄列显示()
    {
        Sta(() =>
        {
            var emps = new List<DigitalEmployee> { Emp("甲", role: "客服") };

            // 3 列（>2）：不显示职位 → 卡片只有头像 + 姓名
            var wide = (StackPanel)PanelOf(EmployeeBoardNode.Create(emps, 3)).Children[0];
            Assert.Equal(2, wide.Children.Count);

            // 2 列：显示职位 → 头像 + 姓名 + 职位
            var narrow = (StackPanel)PanelOf(EmployeeBoardNode.Create(emps, 2)).Children[0];
            Assert.Equal(3, narrow.Children.Count);
            Assert.Equal("客服", ((Emoji.Wpf.TextBlock)narrow.Children[2]).Text);
        });
    }

    [Fact]
    public void 数据源_展示列表直通与列数钳制()
    {
        var emps = new List<DigitalEmployee> { Emp("甲"), Emp("乙") };
        var src = new EmployeeSource(new PanelItem { DigitalEmployeeColumns = 0 }, emps);

        Assert.True(src.TryGet("emp.items", out var v));
        Assert.Same(emps, v);                                     // 直通：同一实例
        Assert.True(src.TryGet("emp.columnCount", out var c));
        Assert.Equal("3", c);                                     // 0 → 缺省 3

        var src2 = new EmployeeSource(new PanelItem { DigitalEmployeeColumns = 9 }, emps);
        Assert.True(src2.TryGet("emp.columnCount", out var c2));
        Assert.Equal("5", c2);
        Assert.False(src.TryGet("emp.nope", out _));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var emps = new List<DigitalEmployee> { Emp("甲"), Emp("乙") };
            var src = new EmployeeSource(new PanelItem { DigitalEmployeeColumns = 2 }, emps);
            var view = UiCardHost.Build("employees", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var panel = Assert.IsType<WrapPanel>(view!.Element);
            var board = Assert.IsType<EmployeeBoardNode>(panel.Tag);
            Assert.Equal(2, board.Rows.Count);
            Assert.Equal(88d, ((StackPanel)panel.Children[0]).Width);   // 2 列 → 宽 88
            Assert.Equal(Lang.T("nativePanel.digitalEmployees"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
