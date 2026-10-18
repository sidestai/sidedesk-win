using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 计时器卡片的宿主自绘节点（[UI-2] #72 Stage 4e 第十三批，**主面板路径**）：带边框的卡 =
/// 名称 + 编辑字形 + 开始/停止圆钮（矢量图标 + 自绘圆钮模板）+ Viewbox 包裹的时间显示
/// （Consolas，运行态用强调色）+「今日总计」行。
///
/// <para><b>边界</b>：每秒刷新的定时器、开关计时的落库与每日活跃回写、行右键菜单（编辑/删除/设置/
/// 置顶/删除模块）与编辑对话框全在宿主；节点把每行的**时间显示、圆钮、编辑钮**经 <see cref="Rows"/>
/// 暴露给宿主接线，并提供三个公共静态：<see cref="FormatTimeSpan"/>（旧实现主文件与快捷分组各有一份，
/// 这里是唯一实现）、<see cref="ApplyToggleState"/>（两态外观切换）、两枚矢量图标。</para>
///
/// <para><b>与快捷分组的复制版不一致（已知，不在本批统一）</b>：`QuickGroupUIService` 里另有一份
/// 计时器卡实现，视觉已漂移（文字字形「⏹/▶」而非矢量图标、圆角 8 而非主题 Radius(4)、时间不用
/// Consolas 且恒用主文字色、没有编辑钮）。本批只迁主面板路径、外观零变化；两版统一是一次**有意的、
/// 可见的**改动，应单独成批。</para>
///
/// <para>颜色与字号走 token（<c>bg.panel</c>/<c>border</c>/<c>accent</c>/<c>text.main</c>/<c>text.muted</c>、
/// <c>header</c>=24 / <c>body</c>=13 / <c>small</c>=11 / <c>tiny</c>=10 / <c>smallPlus</c>=12）；
/// 两态圆钮色走上一批新增的 <c>timer.running</c>/<c>timer.stopped</c> 常量组。</para>
/// </summary>
public sealed class TimerBoardNode
{
    private const double ToggleSize = 22;
    private const double EditSize = 24;

    private readonly List<(FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, TimerItem Timer)> _rows = new();

    private TimerBoardNode() { }

    /// <summary>工厂：按计时器列表建卡。<paramref name="editMode"/> 决定编辑字形是否可见。</summary>
    public static UIElement Create(IReadOnlyList<TimerItem> items, bool editMode)
    {
        var node = new TimerBoardNode();
        var panel = new StackPanel();
        foreach (var t in items)
            panel.Children.Add(node.BuildCard(t, editMode));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Card 挂右键菜单、TimeDisplay 供每秒刷新、Toggle 挂开关、Edit 挂编辑。</summary>
    public IReadOnlyList<(FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, TimerItem Timer)> Rows => _rows;

    /// <summary>时长格式化（≥1 小时带小时段）—— 旧实现主文件与快捷分组各有一份，这里是唯一实现</summary>
    public static string FormatTimeSpan(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
            return $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        return $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    /// <summary>
    /// 启动计时器显示刷新（#340 契约统一：NativeModePanel 与 QuickGroupWidgetBuilder 各有一份，这里唯一）。
    /// 每 <paramref name="interval"/> 刷一次文本；计时停止自动停。可选 <paramref name="lifecycleOwner"/>
    /// 在 Unloaded 时停止定时器，避免 DispatcherTimer 泄漏。
    /// </summary>
    public static DispatcherTimer StartTimerUpdate(TimerItem timer, TextBlock display, TimeSpan interval, FrameworkElement? lifecycleOwner = null)
    {
        var dispatcherTimer = new DispatcherTimer { Interval = interval };
        dispatcherTimer.Tick += (s, e) =>
        {
            if (!timer.IsRunning || timer.StartTime == null)
            {
                dispatcherTimer.Stop();
                return;
            }
            display.Text = FormatTimeSpan(timer.GetElapsed());
        };
        dispatcherTimer.Start();
        if (lifecycleOwner != null)
            lifecycleOwner.Unloaded += (s, e) => dispatcherTimer.Stop();
        return dispatcherTimer;
    }

    /// <summary>开始/停止圆钮的两态外观（内容换图标、底色换语义色）—— 宿主在自己的点击处理器里调它</summary>
    public static void ApplyToggleState(Button toggle, bool running)
    {
        toggle.Content = running ? StopIcon() : PlayIcon();
        UiTokens.SetBrush(toggle, Control.BackgroundProperty, running ? "timer.stopped" : "timer.running");
    }

    /// <summary>播放图标：白色右指三角形。三角形质心在包围盒中心左侧 4/3px（平底边在左、尖端在右），
    /// 放包围盒居中后视觉仍偏左，故用 RenderTransform 右移该偏移量实现光学居中。</summary>
    public static UIElement PlayIcon() => new Polygon
    {
        Points = new PointCollection { new Point(0, 0), new Point(0, 10), new Point(8, 5) },
        Fill = Brushes.White,
        Width = 8,
        Height = 10,
        RenderTransform = new TranslateTransform(1.33, 0)
    };

    /// <summary>停止图标：白色方块（用几何形状代替字符，确保圆钮内精确居中）</summary>
    public static UIElement StopIcon() => new Rectangle
    {
        Width = 8,
        Height = 8,
        Fill = Brushes.White
    };

    /// <summary>圆钮模板（默认模板的背景是矩形且不被外层 Border 裁剪，故自绘圆角背景）</summary>
    private static ControlTemplate CircleButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        // 圆形：圆角取圆钮尺寸的一半（旧实现写死 11 —— 正好是 ToggleSize 的一半）
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(ToggleSize / 2));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        return template;
    }

    private UIElement BuildCard(TimerItem timer, bool editMode)
    {
        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 3),
            Padding = new Thickness(3),
            BorderThickness = new Thickness(1),
            CornerRadius = Services.ThemeTokens.Radius(4)
        };
        UiTokens.SetBrush(card, Border.BackgroundProperty, "bg.panel");
        UiTokens.SetBrush(card, Border.BorderBrushProperty, "border");

        var mainStack = new StackPanel();

        // 时间显示（先声明，供宿主接线引用）
        var timeDisplay = new Emoji.Wpf.TextBlock
        {
            Text = FormatTimeSpan(timer.GetElapsed()),
            FontSize = UiTokens.Font("header"),   // 旧实现 FS(24)：token header = 24，值相同
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Consolas"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 3)
        };
        UiTokens.SetBrush(timeDisplay, TextBlock.ForegroundProperty, timer.IsRunning ? "accent" : "text.main");
        // 用 Viewbox 包裹实现自适应缩放：时间超长时自动缩小字号以完整显示
        var timeBox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = timeDisplay
        };

        // 标题行：名称 + 开始/停止圆钮 + 编辑字形
        var headerPanel = new DockPanel();

        var nameBlock = new Emoji.Wpf.TextBlock
        {
            Text = timer.Name,
            FontWeight = FontWeights.Bold,
            FontSize = UiTokens.Font("body"),   // 旧实现写死的 13
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.SetBrush(nameBlock, TextBlock.ForegroundProperty, "text.main");

        var toggleBtn = new Button
        {
            Content = timer.IsRunning ? StopIcon() : PlayIcon(),
            Width = ToggleSize,
            Height = ToggleSize,
            FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(0),
            Template = CircleButtonTemplate()
        };
        UiTokens.SetBrush(toggleBtn, Control.BackgroundProperty, timer.IsRunning ? "timer.stopped" : "timer.running");
        DockPanel.SetDock(toggleBtn, Dock.Right);

        var editBtn = new Button
        {
            Content = "✏",
            Width = EditSize,
            Height = EditSize,
            FontSize = UiTokens.Font("smallPlus"),   // 旧实现写死的 12
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Visibility = editMode ? Visibility.Visible : Visibility.Collapsed
        };
        UiTokens.SetBrush(editBtn, Control.ForegroundProperty, "text.muted");
        DockPanel.SetDock(editBtn, Dock.Right);

        headerPanel.Children.Add(editBtn);
        headerPanel.Children.Add(toggleBtn);
        headerPanel.Children.Add(nameBlock);

        mainStack.Children.Add(headerPanel);
        mainStack.Children.Add(timeBox);

        // 今日统计
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (timer.DailyRecords.TryGetValue(today, out int todaySeconds) && todaySeconds > 0)
        {
            var todayStat = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.todayTotal", FormatTimeSpan(TimeSpan.FromSeconds(todaySeconds))),
                FontSize = UiTokens.Font("small"),   // 旧实现写死的 11
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            };
            UiTokens.SetBrush(todayStat, TextBlock.ForegroundProperty, "text.muted");
            mainStack.Children.Add(todayStat);
        }

        card.Child = mainStack;
        _rows.Add((card, timeDisplay, toggleBtn, editBtn, timer));
        return card;
    }
}
