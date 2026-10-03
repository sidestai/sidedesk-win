using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 倒计时卡片的宿主自绘节点（[UI-2] #72 Stage 4e 第十四批）：带边框的卡 = 名称 + 编辑字形 +
/// 启动/暂停圆钮（矢量图标 + 自绘圆钮模板）+ Viewbox 包裹的剩余时间（Consolas，三态语义色）+
/// 摘要行（总时长与提醒方式）。
///
/// <para><b>边界</b>：每秒 tick、到期判定与提醒（闪烁 / 弹窗 / 休眠 / 关机）、行右键菜单
/// （编辑 / 重置 / 删除 / 设置 / 隐藏外框 / 置顶 / 删除模块）、启动与暂停的结算落库、编辑对话框
/// 全在宿主；节点把每行的**时间显示、圆钮、编辑钮**经 <see cref="Rows"/> 暴露给宿主接线，并导出
/// 纯函数与语义外观方法（见 <see cref="FormatCountdown"/> / <see cref="Summary"/> /
/// <see cref="MarkRunning"/> / <see cref="MarkPaused"/> / <see cref="MarkFinished"/>）。</para>
///
/// <para><b>三态语义色</b>：本批随卡片迁移把三个颜色字面量提升为 token ——
/// <c>countdown.running</c>（旧实现的 WPF `Brushes.DarkOrange`）、<c>countdown.ready</c>
/// （旧实现的 rgb(46,160,67) —— 暂停与可启动态）、<c>countdown.finished</c>（旧实现的 WPF
/// `Brushes.OrangeRed`）。色值与旧字面量逐位相同，有单测钉住。</para>
///
/// <para><b>重复口径</b>：<see cref="PlayIcon"/> 与圆钮模板在计时器节点里各有一份 —— 这是第 2 份
/// 复制。按 <c>UiTokens</c> 的收敛先例（同类片段达到第 5 份时才抽公共点），此处先如实重复，
/// 待同类节点再多几个时统一收敛。</para>
/// </summary>
public sealed class CountdownBoardNode
{
    private const double ToggleSize = 22;
    private const double EditSize = 24;

    private readonly List<(FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, CountdownItem Countdown)> _rows = new();

    private CountdownBoardNode() { }

    /// <summary>工厂：按倒计时列表建卡。<paramref name="editMode"/> 决定编辑字形是否可见。</summary>
    public static UIElement Create(IReadOnlyList<CountdownItem> items, bool editMode)
    {
        var node = new CountdownBoardNode();
        var panel = new StackPanel();
        foreach (var cd in items)
            panel.Children.Add(node.BuildCard(cd, editMode));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Card 挂右键菜单、TimeDisplay 供每秒刷新、Toggle 挂开关、Edit 挂编辑。</summary>
    public IReadOnlyList<(FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, CountdownItem Countdown)> Rows => _rows;

    /// <summary>格式化倒计时显示：始终 HH:MM:SS。**天花板取整**（旧实现同款，注释原文：修「15:00 跳 14:58」
    /// —— 剩余带小数，截断会跳秒），故此处不能用截断式取整。</summary>
    public static string FormatCountdown(TimeSpan ts)
    {
        var c = TimeSpan.FromSeconds(Math.Ceiling(ts.TotalSeconds));
        return $"{(int)c.TotalHours:D2}:{c.Minutes:D2}:{c.Seconds:D2}";
    }

    /// <summary>摘要行：总时长 + 提醒方式 +（已到期 / 已暂停标注）</summary>
    public static string Summary(CountdownItem cd)
    {
        var parts = new List<string>();
        var total = TimeSpan.FromSeconds(cd.TotalSeconds);
        parts.Add(Lang.TF("nativePanel.hMinInTotal", (int)total.TotalHours, total.Minutes));

        var reminds = new List<string>();
        if (cd.RemindFlash) reminds.Add(Lang.T("common.flash"));
        if (cd.RemindPopup) reminds.Add(Lang.T("common.popup"));
        if (cd.RemindAction == "Hibernate") reminds.Add(Lang.T("nativePanel.hibernate"));
        else if (cd.RemindAction == "Shutdown") reminds.Add(Lang.T("nativePanel.shutDown"));
        if (reminds.Count > 0)
            parts.Add(Lang.T("nativePanel.at") + string.Join("/", reminds));

        if (cd.IsFinished) parts.Add(Lang.T("nativePanel.overdue"));
        else if (!cd.IsRunning && cd.GetRemaining().TotalSeconds < cd.TotalSeconds) parts.Add(Lang.T("nativePanel.paused"));

        return string.Join("  |  ", parts);
    }

    /// <summary>启动态外观：圆钮换暂停图标与运行色、悬停文案换「暂停」、时间显示转强调色</summary>
    public static void MarkRunning(Button toggle, TextBlock timeDisplay)
    {
        toggle.Content = PauseIcon();
        UiTokens.SetBrush(toggle, Control.BackgroundProperty, "countdown.running");
        toggle.ToolTip = Lang.T("common.pause");
        UiTokens.SetBrush(timeDisplay, TextBlock.ForegroundProperty, "accent");
    }

    /// <summary>暂停态外观：圆钮换播放图标与就绪色、悬停文案换「开始」，并按结算后的剩余重写时间显示</summary>
    public static void MarkPaused(Button toggle, TextBlock timeDisplay, CountdownItem cd)
    {
        toggle.Content = PlayIcon();
        UiTokens.SetBrush(toggle, Control.BackgroundProperty, "countdown.ready");
        toggle.ToolTip = Lang.T("common.start");
        timeDisplay.Text = FormatCountdown(cd.GetRemaining());
        UiTokens.SetBrush(timeDisplay, TextBlock.ForegroundProperty, "text.main");
    }

    /// <summary>到期态外观：时间显示归零并转到期色，圆钮换播放图标与就绪色、悬停文案换「重新开始」</summary>
    public static void MarkFinished(Button toggle, TextBlock timeDisplay)
    {
        timeDisplay.Text = "00:00:00";
        UiTokens.SetBrush(timeDisplay, TextBlock.ForegroundProperty, "countdown.finished");
        toggle.Content = PlayIcon();
        UiTokens.SetBrush(toggle, Control.BackgroundProperty, "countdown.ready");
        toggle.ToolTip = Lang.T("nativePanel.restart");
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

    /// <summary>暂停图标：白色双竖线（3×9 两块，间距 2）</summary>
    public static UIElement PauseIcon()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new Rectangle { Width = 3, Height = 9, Fill = Brushes.White });
        panel.Children.Add(new Rectangle { Width = 3, Height = 9, Fill = Brushes.White, Margin = new Thickness(2, 0, 0, 0) });
        return panel;
    }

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

    private UIElement BuildCard(CountdownItem cd, bool editMode)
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

        // 剩余时间显示（三态：运行 accent / 已到期 countdown.finished / 其余 text.main）
        var timeDisplay = new Emoji.Wpf.TextBlock
        {
            Text = FormatCountdown(cd.GetRemaining()),
            FontSize = UiTokens.Font("header"),   // 旧实现 FS(24)：token header = 24，值相同
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Consolas"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 3)
        };
        UiTokens.SetBrush(timeDisplay, TextBlock.ForegroundProperty,
            cd.IsRunning ? "accent" : cd.IsFinished ? "countdown.finished" : "text.main");
        var timeBox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = timeDisplay
        };

        // 标题行：名称 + 启动/暂停圆钮 + 编辑按钮
        var headerPanel = new DockPanel();

        var nameBlock = new Emoji.Wpf.TextBlock
        {
            Text = cd.Name,
            FontWeight = FontWeights.Bold,
            FontSize = UiTokens.Font("body"),   // 旧实现 FS(13)
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.SetBrush(nameBlock, TextBlock.ForegroundProperty, "text.main");

        var toggleBtn = new Button
        {
            Content = cd.IsRunning ? PauseIcon() : PlayIcon(),
            Width = ToggleSize,
            Height = ToggleSize,
            FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Padding = new Thickness(0),
            Template = CircleButtonTemplate(),
            ToolTip = cd.IsRunning ? Lang.T("common.pause") : Lang.T("common.start")
        };
        UiTokens.SetBrush(toggleBtn, Control.BackgroundProperty, cd.IsRunning ? "countdown.running" : "countdown.ready");
        DockPanel.SetDock(toggleBtn, Dock.Right);

        var editBtn = new Button
        {
            Content = "✏",
            Width = EditSize,
            Height = EditSize,
            FontSize = UiTokens.Font("smallPlus"),   // 旧实现 FS(12)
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

        // 摘要行：总时长 + 提醒方式（始终显示，旧实现如此）
        var infoLine = new Emoji.Wpf.TextBlock
        {
            Text = Summary(cd),
            FontSize = UiTokens.Font("small"),   // 旧实现 FS(11)
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        UiTokens.SetBrush(infoLine, TextBlock.ForegroundProperty, "text.muted");
        mainStack.Children.Add(infoLine);

        card.Child = mainStack;
        _rows.Add((card, timeDisplay, toggleBtn, editBtn, cd));
        return card;
    }
}
