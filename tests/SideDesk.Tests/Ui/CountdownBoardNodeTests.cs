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
/// 倒计时卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第十四批）。钉住：
/// ① 行结构（边框卡 / 名称 + 编辑钮 + 启动暂停圆钮 + Viewbox 剩余时间 + 摘要行）与五元组位置契约；
/// ② **三态语义色**（运行 / 就绪 / 已到期）的资源引用与语义名映射，以及三个 <c>Mark*</c> 语义方法的切换；
/// ③ 编辑字形仅编辑模式可见；④ <see cref="CountdownBoardNode.FormatCountdown"/> 的**天花板取整**
/// 与「≥24 小时按 TotalHours 计」的既有口径（与计时器卡的时长格式化**刻意不同**）；
/// ⑤ <see cref="CountdownBoardNode.Summary"/> 的文案与状态标注；⑥ 双竖线暂停图标；⑦ 数据源直通；⑧ 端到端两态。
///
/// <para><b>为什么不钉字号数值</b>：同计时器节点测试 —— 节点字号经 <c>UiTokens.Font</c> 查资源，
/// 单测宿主没有 <c>Application</c>（查不到即回落），数值断言会随宿主环境漂移。</para>
/// </summary>
public class CountdownBoardNodeTests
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

    private static CountdownItem Cd(string name, int totalSeconds = 3600, double? remaining = null,
        bool running = false, bool finished = false)
        => new()
        {
            Name = name,
            TotalSeconds = totalSeconds,
            RemainingSeconds = remaining ?? totalSeconds,
            IsRunning = running,
            IsFinished = finished,
        };

    private static PanelOfResult PanelOf(UIElement el)
        => new((StackPanel)el, (CountdownBoardNode)((FrameworkElement)el).Tag);

    private sealed record PanelOfResult(StackPanel Panel, CountdownBoardNode Node);

    private static StackPanel CardBody(FrameworkElement card) => Assert.IsType<StackPanel>(((Border)card).Child);
    private static DockPanel HeaderOf(FrameworkElement card) => Assert.IsType<DockPanel>(CardBody(card).Children[0]);
    private static Viewbox TimeBoxOf(FrameworkElement card) => Assert.IsType<Viewbox>(CardBody(card).Children[1]);

    [Fact]
    public void 行结构_边框卡与名称与两钮与时间显示与摘要行()
    {
        Sta(() =>
        {
            var items = new List<CountdownItem> { Cd("泡茶"), Cd("开会", running: true) };
            var (panel, board) = PanelOf(CountdownBoardNode.Create(items, editMode: false));

            Assert.Equal(2, board.Rows.Count);
            for (var i = 0; i < 2; i++) Assert.Same(panel.Children[i], board.Rows[i].Card);

            var card = Assert.IsType<Border>(panel.Children[0]);
            Assert.Equal(new Thickness(0, 0, 0, 3), card.Margin);
            Assert.Equal(new Thickness(3), card.Padding);
            Assert.Equal(new Thickness(1), card.BorderThickness);
            Assert.Equal(SideDesk.Services.ThemeTokens.Radius(4).TopLeft, card.CornerRadius.TopLeft);
            Assert.IsNotType<SolidColorBrush>(card.ReadLocalValue(Border.BackgroundProperty));
            Assert.IsNotType<SolidColorBrush>(card.ReadLocalValue(Border.BorderBrushProperty));

            // 标题行顺序：编辑钮 → 圆钮 → 名称
            var header = HeaderOf(card);
            Assert.Same(board.Rows[0].Edit, header.Children[0]);
            Assert.Same(board.Rows[0].Toggle, header.Children[1]);
            Assert.Equal("泡茶", Assert.IsType<Emoji.Wpf.TextBlock>(header.Children[2]).Text);

            // 时间显示：Viewbox 包裹，等宽字体，文本取 FormatCountdown
            var timeDisplay = Assert.IsType<Emoji.Wpf.TextBlock>(TimeBoxOf(card).Child);
            Assert.Same(board.Rows[0].TimeDisplay, timeDisplay);
            Assert.Equal("Consolas", timeDisplay.FontFamily.Source);
            Assert.Equal("01:00:00", timeDisplay.Text);
            Assert.Equal(Stretch.Uniform, TimeBoxOf(card).Stretch);
            Assert.Equal(StretchDirection.DownOnly, TimeBoxOf(card).StretchDirection);

            // 摘要行：始终显示（旧实现如此），在标题行与时间显示之后
            var body = CardBody(card);
            Assert.Equal(3, body.Children.Count);
            var infoLine = Assert.IsType<Emoji.Wpf.TextBlock>(body.Children[2]);
            Assert.Equal(CountdownBoardNode.Summary(items[0]), infoLine.Text);
            Assert.IsNotType<SolidColorBrush>(infoLine.ReadLocalValue(TextBlock.ForegroundProperty));

            Assert.Same(items[0], board.Rows[0].Countdown);
            Assert.Same(items[1], board.Rows[1].Countdown);
        });
    }

    [Fact]
    public void 三态语义色_资源引用与映射_且标记方法会更换引用()
    {
        Sta(() =>
        {
            Assert.Equal("BrushCountdownRunning", UiCardHost.Registries.ResourceKey("brush", "countdown.running"));
            Assert.Equal("BrushCountdownReady", UiCardHost.Registries.ResourceKey("brush", "countdown.ready"));
            Assert.Equal("BrushCountdownFinished", UiCardHost.Registries.ResourceKey("brush", "countdown.finished"));

            var items = new List<CountdownItem> { Cd("就绪"), Cd("跑着", running: true), Cd("到期了", finished: true) };
            var (_, board) = PanelOf(CountdownBoardNode.Create(items, editMode: false));

            // 圆钮底色是资源引用（不是硬编码画刷）：就绪态与运行态各自不同
            var ready = board.Rows[0].Toggle;
            var running = board.Rows[1].Toggle;
            var readyLocal = ready.ReadLocalValue(Control.BackgroundProperty);
            var runningLocal = running.ReadLocalValue(Control.BackgroundProperty);
            Assert.IsNotType<SolidColorBrush>(readyLocal);
            Assert.IsNotType<SolidColorBrush>(runningLocal);
            Assert.NotSame(readyLocal, runningLocal);

            // 内容：就绪 → 播放三角；运行 → 双竖线
            Assert.IsType<Polygon>(ready.Content);
            Assert.IsType<StackPanel>(running.Content);

            // 到期行的时间显示走到期色；未到期的走主文字色
            var finishedLocal = board.Rows[2].TimeDisplay.ReadLocalValue(TextBlock.ForegroundProperty);
            var idleLocal = board.Rows[0].TimeDisplay.ReadLocalValue(TextBlock.ForegroundProperty);
            Assert.IsNotType<SolidColorBrush>(finishedLocal);
            Assert.NotSame(finishedLocal, idleLocal);

            // 语义方法切换外观：MarkRunning / MarkPaused / MarkFinished
            var toggle = board.Rows[0].Toggle;
            var time = board.Rows[0].TimeDisplay;
            CountdownBoardNode.MarkRunning(toggle, time);
            Assert.IsType<StackPanel>(toggle.Content);
            Assert.NotSame(readyLocal, toggle.ReadLocalValue(Control.BackgroundProperty));
            Assert.Equal(Lang.T("common.pause"), toggle.ToolTip);

            CountdownBoardNode.MarkPaused(toggle, time, items[0]);
            Assert.IsType<Polygon>(toggle.Content);
            Assert.Equal(Lang.T("common.start"), toggle.ToolTip);
            Assert.Equal(CountdownBoardNode.FormatCountdown(items[0].GetRemaining()), time.Text);

            CountdownBoardNode.MarkFinished(toggle, time);
            Assert.Equal("00:00:00", time.Text);
            Assert.IsType<Polygon>(toggle.Content);
            Assert.Equal(Lang.T("nativePanel.restart"), toggle.ToolTip);
        });
    }

    [Fact]
    public void 编辑字形_仅编辑模式可见()
    {
        Sta(() =>
        {
            var items = new List<CountdownItem> { Cd("甲") };

            var (_, closed) = PanelOf(CountdownBoardNode.Create(items, editMode: false));
            Assert.Equal(Visibility.Collapsed, closed.Rows[0].Edit.Visibility);

            var (_, open) = PanelOf(CountdownBoardNode.Create(items, editMode: true));
            Assert.Equal(Visibility.Visible, open.Rows[0].Edit.Visibility);
            Assert.Equal("✏", open.Rows[0].Edit.Content);
            Assert.Equal(24d, open.Rows[0].Edit.Width);
        });
    }

    [Fact]
    public void 时长格式化_天花板取整与超24小时按总小时计()
    {
        Assert.Equal("00:00:15", CountdownBoardNode.FormatCountdown(TimeSpan.FromSeconds(15)));
        // 天花板取整（旧实现注释：剩余带小数，截断会跳秒 —— 14.001 秒必须显示 15 而不是 14）
        Assert.Equal("00:00:15", CountdownBoardNode.FormatCountdown(TimeSpan.FromSeconds(14.001)));
        Assert.Equal("00:00:00", CountdownBoardNode.FormatCountdown(TimeSpan.Zero));
        Assert.Equal("02:03:04", CountdownBoardNode.FormatCountdown(new TimeSpan(2, 3, 4)));
        // ≥24 小时**按 TotalHours 计**（与计时器卡的 FormatTimeSpan 丢弃天数段刻意不同）
        Assert.Equal("25:00:00", CountdownBoardNode.FormatCountdown(TimeSpan.FromHours(25)));
    }

    [Fact]
    public void 摘要行_总时长与提醒方式与状态标注()
    {
        var plain = Cd("默认");   // 模型默认：闪烁开、弹窗开、到时操作 None
        Assert.Equal(
            Lang.TF("nativePanel.hMinInTotal", 1, 0) + "  |  " + Lang.T("nativePanel.at")
                + Lang.T("common.flash") + "/" + Lang.T("common.popup"),
            CountdownBoardNode.Summary(plain));

        Assert.EndsWith(Lang.T("nativePanel.overdue"), CountdownBoardNode.Summary(Cd("到期", finished: true)));
        Assert.EndsWith(Lang.T("nativePanel.paused"), CountdownBoardNode.Summary(Cd("暂停", remaining: 300)));

        var hibernate = Cd("休眠");
        hibernate.RemindFlash = false;
        hibernate.RemindPopup = false;
        hibernate.RemindAction = "Hibernate";
        Assert.Equal(
            Lang.TF("nativePanel.hMinInTotal", 1, 0) + "  |  " + Lang.T("nativePanel.at") + Lang.T("nativePanel.hibernate"),
            CountdownBoardNode.Summary(hibernate));
    }

    [Fact]
    public void 暂停图标_白色双竖线()
    {
        Sta(() =>
        {
        var panel = Assert.IsType<StackPanel>(CountdownBoardNode.PauseIcon());
        Assert.Equal(Orientation.Horizontal, panel.Orientation);
        Assert.Equal(2, panel.Children.Count);
        var bars = panel.Children.Cast<Rectangle>().ToList();
        Assert.All(bars, r => Assert.Equal(3d, r.Width));
        Assert.All(bars, r => Assert.Equal(9d, r.Height));
        Assert.All(bars, r => Assert.Same(Brushes.White, r.Fill));
        Assert.Equal(2d, bars[1].Margin.Left);

        var play = Assert.IsType<Polygon>(CountdownBoardNode.PlayIcon());
        Assert.Equal(8d, play.Width);
        Assert.Equal(10d, play.Height);
        Assert.Same(Brushes.White, play.Fill);
        });
    }

    [Fact]
    public void 数据源_列表直通与编辑模式槽位()
    {
        var item = new PanelItem { CountdownItems = new List<CountdownItem> { Cd("甲") } };

        var src = new CountdownSource(item, editMode: true);
        Assert.True(src.TryGet("countdown.items", out var v));
        Assert.Same(item.CountdownItems, v);          // 直通：同一实例
        Assert.True(src.TryGet("countdown.editMode", out var e));
        Assert.Equal("true", e);
        Assert.False(src.TryGet("cd.nope", out _));

        // 列表为 null 时给空表，不抛
        var src2 = new CountdownSource(new PanelItem(), editMode: false);
        Assert.True(src2.TryGet("countdown.items", out var v2));
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<CountdownItem>>(v2));
        Assert.True(src2.TryGet("countdown.editMode", out var e2));
        Assert.Equal("false", e2);
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出两态()
    {
        Sta(() =>
        {
            var emptyItem = new PanelItem();
            var empty = UiCardHost.Build("countdown", new CountdownSource(emptyItem, false), null, out var r1);
            Assert.True(empty != null, $"倒计时卡没通过校验或渲染：{r1}");
            var emptyBoard = Assert.IsType<CountdownBoardNode>(Assert.IsType<StackPanel>(empty!.Element).Tag);
            Assert.Empty(emptyBoard.Rows);
            Assert.Equal(Lang.T("nativePanel.countdown"),
                UiCardHost.ResolveTitle(empty.Document, new CountdownSource(emptyItem, false)));

            var item = new PanelItem
            {
                CountdownItems = new List<CountdownItem> { Cd("甲"), Cd("乙", running: true) }
            };
            var view = UiCardHost.Build("countdown", new CountdownSource(item, editMode: true), null, out var r2);
            Assert.True(view != null, r2);
            var board = Assert.IsType<CountdownBoardNode>(Assert.IsType<StackPanel>(view!.Element).Tag);
            Assert.Equal(2, board.Rows.Count);
            Assert.IsType<Polygon>(board.Rows[0].Toggle.Content);
            Assert.IsType<StackPanel>(board.Rows[1].Toggle.Content);
            Assert.Equal(Visibility.Visible, board.Rows[0].Edit.Visibility);
        });
    }
}
