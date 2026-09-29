using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Services.Modules;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 番茄钟表盘（P3 Sidecar 批次宿主自绘节点）：环形表盘 + mm:ss 剩余时间，
/// 视觉逐字搬自旧 BuildPomodoroWidget（Viewbox DownOnly 最大 100 / 白环 3px / Consolas 粗体）。
///
/// <para>颜色走随包常量资源（<c>text.onDark</c>）—— 旧实现的 <c>Brushes.White</c> 字面量
/// 属主题耦合，借迁移一并出清。数据由 <see cref="Update"/> 每秒重读快照
/// （渲染器经 <c>ctx.Rebinders</c> 在 UI 线程驱动，见 UiRenderer.Rerun）。</para>
/// </summary>
public sealed class PomodoroTimerNode : Viewbox
{
    private readonly TextBlock _timeText;

    private PomodoroTimerNode(PomodoroSnapshot snap)
    {
        Stretch = Stretch.Uniform;
        StretchDirection = StretchDirection.DownOnly;
        MaxWidth = 100;
        MaxHeight = 100;
        HorizontalAlignment = HorizontalAlignment.Center;

        // 环与文字的颜色：随包常量（底色 brand.pomodoro 是常量，其上的前景也必须是常量，同 activity 格子的约定）
        var onDarkKey = UiCardHost.Registries.ResourceKey("brush", "text.onDark") ?? "BrushTextOnDark";

        var ring = new Ellipse
        {
            StrokeThickness = 3,
            Fill = Brushes.Transparent,   // 占位：立刻被资源引用覆盖
        };
        ring.SetResourceReference(Shape.StrokeProperty, onDarkKey);

        _timeText = new TextBlock
        {
            // 字号走随包字号 token（FontSizexxx 资源引用随排版设置缩放）：
            // 旧实现是 FS(22) 字面量 —— token 表无 22 档，取语义最近的 Title(20)，偏差 2px 有意接受
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Consolas"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _timeText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeTitle");
        _timeText.SetResourceReference(TextBlock.ForegroundProperty, onDarkKey);

        var grid = new Grid { Width = 100, Height = 100 };
        grid.Children.Add(ring);
        grid.Children.Add(_timeText);
        Child = grid;
        Update(snap);
    }

    public static PomodoroTimerNode Create(PomodoroSnapshot snap) => new(snap);

    /// <summary>每秒重读快照（渲染器 Changed → Rerun → Rebinders → 这里）。</summary>
    public void Update(PomodoroSnapshot snap) => _timeText.Text = Format(snap.RemainingSeconds);

    /// <summary>mm:ss，天花板取整防跳秒（与旧 FormatPomodoroTime / FormatCountdown 同语义）。</summary>
    private static string Format(double seconds)
    {
        var c = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        return $"{(int)c.TotalMinutes:D2}:{c.Seconds:D2}";
    }
}
