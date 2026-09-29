using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>比例条数据（饼图节点输入）。颜色是**已解析**的画刷（渲染器经语义名/用户色回落得到）。</summary>
public sealed record PieSliceData(double Value, Color Color);

/// <summary>
/// 比例条（自绘批次）：track（主题 bg.input，资源引用随换肤）+ fill（渲染器解析好的画刷）。
/// 旧实现是 Border(track) 内嵌 Grid 双 Star 列 —— 这里等价复现，填充比 = value/100。
/// </summary>
public sealed class RatioBarNode
{
    /// <summary><paramref name="trackKey"/> 是主题资源键（渲染器从 token 表查出），保证 track 随换肤。</summary>
    public static UIElement Create(double value0to100, Brush fill, double height, string trackKey)
    {
        var ratio = Math.Clamp(value0to100 / 100.0, 0, 1);
        var track = new Border
        {
            Height = height,
            Background = Brushes.Transparent,   // 占位：立刻被资源引用覆盖（避免 Colors.* 字面量）
            ClipToBounds = true,
            CornerRadius = TryRadius("small")
        };
        track.SetResourceReference(Border.BackgroundProperty, trackKey);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition
        { Width = new GridLength(Math.Max(ratio, 0.0001), GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition
        { Width = new GridLength(1 - Math.Min(ratio, 0.9999), GridUnitType.Star) });
        var fillBorder = new Border { Background = fill, CornerRadius = TryRadius("small") };
        Grid.SetColumn(fillBorder, 0);
        grid.Children.Add(fillBorder);
        track.Child = grid;
        return track;
    }

    private static CornerRadius TryRadius(string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("radius", semantic);
        return key != null && System.Windows.Application.Current?.TryFindResource(key) is CornerRadius r
            ? r : default;   // 查不到（token 表损坏级别故障）时的中性兜底，与旧实现 ThemeTokens.Radius 的字面量回落等价
    }
}

/// <summary>
/// 饼图（自绘批次）：Canvas 弧形几何，逐字搬自旧实现（DrawScreenTimePie / ScreenTimePieSlice）——
/// &lt;1% 扇区跳过、整圆退化成 Ellipse、半径 = min(w,h)/2−6（下限 20）、尺寸变化重绘。
/// </summary>
public sealed class PieChartNode
{
    private readonly IReadOnlyList<PieSliceData> _slices;

    private PieChartNode(IReadOnlyList<PieSliceData> slices) => _slices = slices;

    public static UIElement Create(IReadOnlyList<PieSliceData> slices, double height)
    {
        var canvas = new Canvas { Height = height, HorizontalAlignment = HorizontalAlignment.Stretch };
        var node = new PieChartNode(slices);
        canvas.Loaded += (_, _) => node.Draw(canvas);
        canvas.SizeChanged += (_, e) => node.Draw(canvas);
        return canvas;
    }

    private void Draw(Canvas canvas)
    {
        canvas.Children.Clear();
        double total = 0;
        foreach (var s in _slices) total += s.Value;
        if (total <= 0) return;

        double w = canvas.ActualWidth > 0 ? canvas.ActualWidth : 220;
        double h = canvas.Height;
        double radius = Math.Min(w, h) / 2 - 6;
        if (radius < 20) radius = 20;
        double cx = w / 2, cy = h / 2;

        double angle = 0;
        var stroke = FindStroke();
        foreach (var s in _slices)
        {
            double ratio = s.Value / total;
            if (ratio < 0.01) continue;
            double sweep = ratio * 360;
            canvas.Children.Add(PieSlice(cx, cy, radius, angle, sweep, s.Color, stroke));
            angle += sweep;
        }
    }

    private static Brush? FindStroke()
    {
        var key = UiCardHost.Registries.ResourceKey("brush", "border");
        return key == null ? null : System.Windows.Application.Current?.TryFindResource(key) as Brush;
    }

    private static UIElement PieSlice(double cx, double cy, double r, double startAngle,
        double sweepAngle, Color color, Brush? stroke)
    {
        var brush = new SolidColorBrush(color);
        if (sweepAngle >= 359.9)
        {
            var el = new Ellipse { Width = r * 2, Height = r * 2, Fill = brush, Stroke = stroke, StrokeThickness = 1 };
            Canvas.SetLeft(el, cx - r);
            Canvas.SetTop(el, cy - r);
            return el;
        }
        var path = new Path { Fill = brush, Stroke = stroke, StrokeThickness = 1 };
        double startRad = (startAngle - 90) * Math.PI / 180;
        double endRad = (startAngle + sweepAngle - 90) * Math.PI / 180;
        double x1 = cx + r * Math.Cos(startRad);
        double y1 = cy + r * Math.Sin(startRad);
        double x2 = cx + r * Math.Cos(endRad);
        double y2 = cy + r * Math.Sin(endRad);
        var geo = new PathGeometry();
        var fig = new PathFigure { StartPoint = new Point(cx, cy), IsClosed = true };
        fig.Segments.Add(new LineSegment(new Point(x1, y1), true));
        fig.Segments.Add(new ArcSegment(new Point(x2, y2), new Size(r, r), 0, sweepAngle > 180,
            SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(new Point(cx, cy), true));
        geo.Figures.Add(fig);
        path.Data = geo;
        return path;
    }
}
