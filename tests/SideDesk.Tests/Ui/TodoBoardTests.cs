using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 待办卡的自绘节点与数据源（[UI-2] #72 Stage 4e 批次）。钉住：① 行数与位置契约
/// <c>Rows[i] ↔ 第 i 条</c>；② 完成态样式（删除线 + 弱化色）；③ 任务时间的闹钟图标两路；
/// ④ 文本悬停提示与末端省略号；⑤ 数据源的「未完成在前」；⑥ 真卡片声明端到端渲染。
/// </summary>
public class TodoBoardTests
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

    private static PanelItem ItemWith(params TodoItem[] todos) => new() { TodoItems = todos.ToList() };

    private static TodoItem Todo(string text, bool done = false, DateTime? due = null, int remindBefore = -1)
        => new() { Text = text, IsDone = done, DueTime = due, RemindBeforeMinutes = remindBefore };

    /// <summary>把节点挂进带主题资源的宿主并成形，让资源引用（前景色等）真解析出来</summary>
    private static TodoBoardNode HostOf(IReadOnlyList<TodoItem> todos)
    {
        var host = new Grid
        {
            Resources = new ResourceDictionary
            {
                ["BrushTextMain"] = new SolidColorBrush(Color.FromRgb(1, 2, 3)),
                ["BrushTextMuted"] = new SolidColorBrush(Color.FromRgb(4, 5, 6)),
            }
        };
        var el = TodoBoardNode.Create(todos);
        host.Children.Add(el);
        host.Measure(new Size(600, 600));
        host.Arrange(new Rect(0, 0, 600, 600));
        host.UpdateLayout();
        return (TodoBoardNode)((FrameworkElement)el).Tag;
    }

    private static Emoji.Wpf.TextBlock TextOf(FrameworkElement textHost)
        => (Emoji.Wpf.TextBlock)((StackPanel)textHost).Children[0];

    private static DockPanel RowPanel(TodoBoardNode board, int i) => (DockPanel)board.Rows[i].Row;

    [Fact]
    public void 行数等于待办数_且位置契约成立()
    {
        Sta(() =>
        {
            var todos = new List<TodoItem> { Todo("A"), Todo("B"), Todo("C") };
            var el = TodoBoardNode.Create(todos);

            var panel = Assert.IsType<StackPanel>(el);
            var board = Assert.IsType<TodoBoardNode>(panel.Tag);
            Assert.Equal(3, panel.Children.Count);
            Assert.Equal(3, board.Rows.Count);
            for (var i = 0; i < 3; i++) Assert.Same(panel.Children[i], board.Rows[i].Row);
        });
    }

    [Fact]
    public void 勾选态随数据_且完成态带删除线与弱化色()
    {
        Sta(() =>
        {
            var board = HostOf(new List<TodoItem> { Todo("未完成"), Todo("已完成", done: true) });

            Assert.False(board.Rows[0].Check.IsChecked);
            Assert.True(board.Rows[1].Check.IsChecked);

            var open = TextOf(board.Rows[0].TextHost);
            var done = TextOf(board.Rows[1].TextHost);
            Assert.Equal("未完成", open.Text);
            Assert.Equal("已完成", done.Text);

            Assert.Null(open.TextDecorations);                       // 未完成：无删除线
            Assert.Same(TextDecorations.Strikethrough, done.TextDecorations);
            Assert.Equal(TextTrimming.CharacterEllipsis, open.TextTrimming);

            // 弱化色 vs 主色：两行解析到的前景画刷必须不同（证明按状态选了不同语义名）
            Assert.NotSame(open.Foreground, done.Foreground);
            Assert.Equal(Color.FromRgb(4, 5, 6), ((SolidColorBrush)done.Foreground).Color);   // muted
            Assert.Equal(Color.FromRgb(1, 2, 3), ((SolidColorBrush)open.Foreground).Color);   // main

            // 整行悬停提示：点击查看详情（带待办文本）
            Assert.Equal(Lang.TF("nativePanel.clickForDetails", "未完成"), board.Rows[0].TextHost.ToolTip);
        });
    }

    [Fact]
    public void 任务时间_有DueTime出闹钟图标并带提示_无则不建()
    {
        Sta(() =>
        {
            var due = new DateTime(2026, 10, 3, 9, 30, 0);
            var board = HostOf(new List<TodoItem>
            {
                Todo("有闹钟", due: due, remindBefore: 15),
                Todo("无闹钟"),
            });

            Assert.Equal(3, RowPanel(board, 0).Children.Count);   // 勾选框 + 闹钟 + 文本
            Assert.Equal(2, RowPanel(board, 1).Children.Count);   // 勾选框 + 文本

            var clock = Assert.IsType<Emoji.Wpf.TextBlock>(RowPanel(board, 0).Children[1]);
            Assert.Equal("⏰", clock.Text);
            Assert.Equal(18d, clock.Width);
            var tip = Assert.IsType<string>(clock.ToolTip);
            Assert.StartsWith("2026-10-03 09:30", tip);
            Assert.Contains(Lang.TF("nativePanel.minutesEarly", 15), tip);

            // 准时（0 分钟）走另一个键；不提醒（-1）时提示只有时间
            var board2 = HostOf(new List<TodoItem>
            {
                Todo("准时", due: due, remindBefore: 0),
                Todo("不提醒", due: due),
            });
            var tipOnTime = (string)((Emoji.Wpf.TextBlock)RowPanel(board2, 0).Children[1]).ToolTip!;
            Assert.Contains(Lang.T("nativePanel.remindOnTime"), tipOnTime);
            var tipSilent = (string)((Emoji.Wpf.TextBlock)RowPanel(board2, 1).Children[1]).ToolTip!;
            Assert.Equal("2026-10-03 09:30", tipSilent);
        });
    }

    [Fact]
    public void 数据源_未完成在前()
    {
        var item = ItemWith(Todo("已完成", done: true), Todo("未完成一"), Todo("未完成二", done: true), Todo("未完成三"));
        var ordered = TodoSource.Ordered(item);

        // LINQ 排序稳定：同一状态组内保持原顺序
        Assert.Equal(new[] { "未完成一", "未完成三", "已完成", "未完成二" }, ordered.Select(t => t.Text).ToArray());

        var src = new TodoSource(item);
        Assert.True(src.TryGet("td.items", out var v));
        var viaSource = Assert.IsAssignableFrom<IReadOnlyList<TodoItem>>(v);
        Assert.Equal(ordered.Select(t => t.Id), viaSource.Select(t => t.Id));   // 排序口径只有一份
        Assert.False(src.TryGet("td.nope", out _));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var item = ItemWith(Todo("一条待办"));
            var src = new TodoSource(item);
            var view = UiCardHost.Build("todo", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var panel = Assert.IsType<StackPanel>(view!.Element);
            var board = Assert.IsType<TodoBoardNode>(panel.Tag);
            Assert.Single(board.Rows);
            Assert.Equal(Lang.T("common.todayTodos"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
