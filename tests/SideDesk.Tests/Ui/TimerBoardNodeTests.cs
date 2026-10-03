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
/// 计时器卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第十三批，**主面板路径**）。钉住：
/// ① 行结构（边框卡 / 名称 + 编辑钮 + 圆钮 + Viewbox 时间显示）与**五元组**位置契约；
/// ② 两态圆钮的**内容交换**（矢量图标：停止态方块 / 运行态三角）与「底色是资源引用而非硬编码画刷」，
/// 连同 <c>timer.running</c> / <c>timer.stopped</c> 两个语义名的映射（第十一批落的常量组，本批首个消费者）；
/// ③ 编辑字形仅编辑模式可见；④ <see cref="TimerBoardNode.FormatTimeSpan"/> 的进位与既有边界；
/// ⑤ 今日总计行只在当日有记录时出现；⑥ 数据源直通与编辑模式槽位；⑦ 真卡片端到端（两态）。
///
/// <para><b>为什么不钉字号数值</b>：节点字号经 <c>UiTokens.Font</c> 查 <c>FontSize*</c> 资源，
/// 而单测宿主没有 <c>Application</c>（资源查不到就回落），数值断言会随宿主环境漂移 ——
/// 既有节点测试同样只对 <c>FS(n)</c> 这类定值断言。故这里钉「语义名 → 资源键」的映射。</para>
/// </summary>
public class TimerBoardNodeTests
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

    private static TimerItem Timer(string name, bool running = false, double elapsedSeconds = 0)
        => new() { Name = name, IsRunning = running, ElapsedTime = TimeSpan.FromSeconds(elapsedSeconds) };

    private static PanelOfResult PanelOf(UIElement el)
        => new((StackPanel)el, (TimerBoardNode)((FrameworkElement)el).Tag);

    private sealed record PanelOfResult(StackPanel Panel, TimerBoardNode Node);

    private static StackPanel CardBody(FrameworkElement card) => Assert.IsType<StackPanel>(((Border)card).Child);
    private static DockPanel HeaderOf(FrameworkElement card) => Assert.IsType<DockPanel>(CardBody(card).Children[0]);
    private static Viewbox TimeBoxOf(FrameworkElement card) => Assert.IsType<Viewbox>(CardBody(card).Children[1]);

    [Fact]
    public void 行结构_边框卡与名称与两钮与时间显示()
    {
        Sta(() =>
        {
            var timers = new List<TimerItem> { Timer("专注", elapsedSeconds: 65), Timer("休息") };
            var (panel, board) = PanelOf(TimerBoardNode.Create(timers, editMode: false));

            Assert.Equal(2, board.Rows.Count);
            for (var i = 0; i < 2; i++) Assert.Same(panel.Children[i], board.Rows[i].Card);

            var card = Assert.IsType<Border>(panel.Children[0]);
            Assert.Equal(new Thickness(0, 0, 0, 3), card.Margin);
            Assert.Equal(new Thickness(3), card.Padding);
            Assert.Equal(new Thickness(1), card.BorderThickness);
            Assert.Equal(SideDesk.Services.ThemeTokens.Radius(4).TopLeft, card.CornerRadius.TopLeft);
            Assert.IsNotType<SolidColorBrush>(card.ReadLocalValue(Border.BackgroundProperty));
            Assert.IsNotType<SolidColorBrush>(card.ReadLocalValue(Border.BorderBrushProperty));

            // 标题行顺序：编辑钮 → 圆钮 → 名称（DockPanel 右侧停靠，故编辑钮先加）
            var header = HeaderOf(card);
            Assert.Same(board.Rows[0].Edit, header.Children[0]);
            Assert.Same(board.Rows[0].Toggle, header.Children[1]);
            Assert.Equal("专注", Assert.IsType<Emoji.Wpf.TextBlock>(header.Children[2]).Text);

            // 时间显示：Viewbox 包裹，等宽字体，文本取 FormatTimeSpan
            var timeDisplay = Assert.IsType<Emoji.Wpf.TextBlock>(TimeBoxOf(card).Child);
            Assert.Same(board.Rows[0].TimeDisplay, timeDisplay);
            Assert.Equal("Consolas", timeDisplay.FontFamily.Source);
            Assert.Equal("01:05", timeDisplay.Text);
            Assert.Equal(Stretch.Uniform, TimeBoxOf(card).Stretch);
            Assert.Equal(StretchDirection.DownOnly, TimeBoxOf(card).StretchDirection);

            Assert.Same(timers[0], board.Rows[0].Timer);   // 宿主改的是同一个模型实例
            Assert.Same(timers[1], board.Rows[1].Timer);
        });
    }

    [Fact]
    public void 两态_内容交换_与语义色资源引用()
    {
        Sta(() =>
        {
            var stopped = Timer("停着的");
            var running = Timer("跑着的", running: true);
            var (_, board) = PanelOf(TimerBoardNode.Create(new List<TimerItem> { stopped, running }, editMode: false));

            // 停止态：三角播放图标；运行态：方块停止图标
            Assert.IsType<Polygon>(Assert.IsType<Button>(board.Rows[0].Toggle).Content);
            Assert.IsType<Rectangle>(Assert.IsType<Button>(board.Rows[1].Toggle).Content);

            var toggle = board.Rows[0].Toggle;
            Assert.Equal(22d, toggle.Width);
            Assert.Equal(22d, toggle.Height);

            // 底色是资源引用（不是硬编码画刷），语义名映射到第十一批落的常量组
            var before = toggle.ReadLocalValue(Control.BackgroundProperty);
            Assert.IsNotType<SolidColorBrush>(before);
            Assert.Equal("BrushTimerRunning", UiCardHost.Registries.ResourceKey("brush", "timer.running"));
            Assert.Equal("BrushTimerStopped", UiCardHost.Registries.ResourceKey("brush", "timer.stopped"));

            // 切到运行态：内容换方块，且引用**换了另一个**资源（证明语义名随之切换）
            TimerBoardNode.ApplyToggleState(toggle, running: true);
            Assert.IsType<Rectangle>(toggle.Content);
            Assert.NotSame(before, toggle.ReadLocalValue(Control.BackgroundProperty));

            TimerBoardNode.ApplyToggleState(toggle, running: false);
            Assert.IsType<Polygon>(toggle.Content);
        });
    }

    [Fact]
    public void 编辑字形_仅编辑模式可见()
    {
        Sta(() =>
        {
            var timers = new List<TimerItem> { Timer("甲") };

            var (_, closed) = PanelOf(TimerBoardNode.Create(timers, editMode: false));
            Assert.Equal(Visibility.Collapsed, closed.Rows[0].Edit.Visibility);

            var (_, open) = PanelOf(TimerBoardNode.Create(timers, editMode: true));
            Assert.Equal(Visibility.Visible, open.Rows[0].Edit.Visibility);
            Assert.Equal("✏", open.Rows[0].Edit.Content);
            Assert.Equal(24d, open.Rows[0].Edit.Width);
        });
    }

    [Fact]
    public void 时长格式化_进位与既有边界()
    {
        Assert.Equal("00:05", TimerBoardNode.FormatTimeSpan(TimeSpan.FromSeconds(5)));
        Assert.Equal("01:05", TimerBoardNode.FormatTimeSpan(TimeSpan.FromSeconds(65)));
        Assert.Equal("59:59", TimerBoardNode.FormatTimeSpan(new TimeSpan(0, 59, 59)));
        Assert.Equal("01:00:00", TimerBoardNode.FormatTimeSpan(TimeSpan.FromHours(1)));
        Assert.Equal("01:02:03", TimerBoardNode.FormatTimeSpan(new TimeSpan(1, 2, 3)));
        // ≥24 小时丢弃天数段 —— 旧实现如此，这里钉住以免"顺手修正"成外观变化
        Assert.Equal("01:00:00", TimerBoardNode.FormatTimeSpan(TimeSpan.FromHours(25)));
    }

    [Fact]
    public void 今日总计行_仅当日有记录时出现()
    {
        Sta(() =>
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd");

            var quiet = Timer("静默");
            var (panelQuiet, _) = PanelOf(TimerBoardNode.Create(new List<TimerItem> { quiet }, editMode: false));
            Assert.Equal(2, CardBody((FrameworkElement)panelQuiet.Children[0]).Children.Count);   // 只有标题行与时间显示

            var withToday = Timer("记账中");
            withToday.DailyRecords[today] = 65;
            var (panel2, _) = PanelOf(TimerBoardNode.Create(new List<TimerItem> { withToday }, editMode: false));
            var body = CardBody((FrameworkElement)panel2.Children[0]);
            Assert.Equal(3, body.Children.Count);
            var todayStat = Assert.IsType<Emoji.Wpf.TextBlock>(body.Children[2]);
            Assert.Equal(Lang.TF("nativePanel.todayTotal", "01:05"), todayStat.Text);
            Assert.IsNotType<SolidColorBrush>(todayStat.ReadLocalValue(TextBlock.ForegroundProperty));
        });
    }

    [Fact]
    public void 数据源_列表直通与编辑模式槽位()
    {
        var item = new PanelItem { TimerItems = new List<TimerItem> { Timer("甲") } };

        var src = new TimerSource(item, editMode: true);
        Assert.True(src.TryGet("timer.items", out var v));
        Assert.Same(item.TimerItems, v);                 // 直通：同一实例
        Assert.True(src.TryGet("timer.editMode", out var e));
        Assert.Equal("true", e);
        Assert.False(src.TryGet("tm.nope", out _));

        // 列表为 null 时给空表，不抛
        var src2 = new TimerSource(new PanelItem(), editMode: false);
        Assert.True(src2.TryGet("timer.items", out var v2));
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<TimerItem>>(v2));
        Assert.True(src2.TryGet("timer.editMode", out var e2));
        Assert.Equal("false", e2);
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出两态()
    {
        Sta(() =>
        {
            // 空列表 → 行数为 0，宿主另加空态提示（本测试只管节点与声明这一层）
            var emptyItem = new PanelItem();
            var empty = UiCardHost.Build("timer", new TimerSource(emptyItem, false), null, out var r1);
            Assert.True(empty != null, $"计时器卡没通过校验或渲染：{r1}");
            var emptyBoard = Assert.IsType<TimerBoardNode>(Assert.IsType<StackPanel>(empty!.Element).Tag);
            Assert.Empty(emptyBoard.Rows);
            Assert.Equal(Lang.T("nativePanel.timer"),
                UiCardHost.ResolveTitle(empty.Document, new TimerSource(emptyItem, false)));

            // 有计时器（含一个运行中）→ 行数与两态内容
            var item = new PanelItem
            {
                TimerItems = new List<TimerItem> { Timer("甲", elapsedSeconds: 5), Timer("乙", running: true) }
            };
            var view = UiCardHost.Build("timer", new TimerSource(item, editMode: true), null, out var r2);
            Assert.True(view != null, r2);
            var board = Assert.IsType<TimerBoardNode>(Assert.IsType<StackPanel>(view!.Element).Tag);
            Assert.Equal(2, board.Rows.Count);
            Assert.IsType<Polygon>(board.Rows[0].Toggle.Content);
            Assert.IsType<Rectangle>(board.Rows[1].Toggle.Content);
            Assert.Equal(Visibility.Visible, board.Rows[0].Edit.Visibility);
        });
    }
}
