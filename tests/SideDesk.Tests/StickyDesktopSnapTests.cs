using System.Collections.Generic;
using System.Windows;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 桌面便签磁吸对齐纯几何 <see cref="StickyDesktopService.SnapMove"/> / <see cref="StickyDesktopService.SnapResize"/>
/// 的契约测试。钉住四件事：① 无参照窗时原样返回；② 边/中线在阈值内就近吸附并给出参考线；
/// ③ 超阈值不吸附；④ 缩放支持「边对齐」与「宽/高相等」两种吸附，且结果不小于最小尺寸。
/// 纯函数不碰 UI，无需 STA 线程。
/// </summary>
public class StickyDesktopSnapTests
{
    private static readonly Rect[] None = System.Array.Empty<Rect>();

    // ---------- SnapMove ----------

    [Fact]
    public void 无参照窗_原样返回且无参考线()
    {
        var moving = new Rect(100, 100, 200, 200);
        var r = StickyDesktopService.SnapMove(moving, None);

        Assert.Equal(moving, r.Rect);
        Assert.Empty(r.VerticalGuides);
        Assert.Empty(r.HorizontalGuides);
    }

    [Fact]
    public void 右边就近吸附他窗左边_位移对齐并给竖直参考线()
    {
        var moving = new Rect(100, 100, 200, 200);          // Right = 300
        var others = new[] { new Rect(305, 500, 100, 100) }; // 他窗 Left = 305，相距 5 ≤ 8
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(105, r.Rect.Left);          // 右移 5 使 Right 对齐 305
        Assert.Equal(305, r.Rect.Right);
        Assert.Equal(100, r.Rect.Top);           // Y 方向相距远，不吸附
        Assert.Equal(new[] { 305.0 }, r.VerticalGuides);
        Assert.Empty(r.HorizontalGuides);
    }

    [Fact]
    public void 超出阈值_不吸附()
    {
        var moving = new Rect(100, 100, 200, 200);          // Right = 300
        var others = new[] { new Rect(320, 500, 100, 100) }; // 他窗 Left = 320，相距 20 > 8
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(100, r.Rect.Left);
        Assert.Empty(r.VerticalGuides);
    }

    [Fact]
    public void 中线对中线_就近吸附()
    {
        var moving = new Rect(10, 0, 100, 100);             // CX = 60
        var others = new[] { new Rect(0, 300, 124, 100) };  // 他窗 CX = 62，相距 2（比任何边都近）
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(12, r.Rect.Left);          // 右移 2 使 CX 对齐 62
        Assert.Equal(62, r.Rect.Left + r.Rect.Width / 2);
        Assert.Equal(new[] { 62.0 }, r.VerticalGuides);
    }

    [Fact]
    public void 水平垂直同时吸附()
    {
        var moving = new Rect(100, 100, 200, 200);           // Right=300, Bottom=300
        var others = new[] { new Rect(303, 304, 50, 50) };   // Left=303(距3), Top=304(距4)
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(103, r.Rect.Left);
        Assert.Equal(104, r.Rect.Top);
        Assert.Equal(new[] { 303.0 }, r.VerticalGuides);
        Assert.Equal(new[] { 304.0 }, r.HorizontalGuides);
    }

    [Fact]
    public void 多参照窗_取最近者()
    {
        var moving = new Rect(100, 100, 200, 200);           // Right = 300
        var others = new List<Rect>
        {
            new(307, 500, 50, 50),   // Left=307，距 7
            new(303, 700, 50, 50),   // Left=303，距 3 ← 最近
        };
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(103, r.Rect.Left);          // 吸附到 303（距 3），而非 307（距 7）
        Assert.Equal(new[] { 303.0 }, r.VerticalGuides);
    }

    // ---------- SnapResize ----------

    [Fact]
    public void 缩放右边_对齐他窗右边()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right = 300
        var others = new[] { new Rect(0, 0, 305, 50) };     // 他窗 Right = 305，距 5
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(100, r.Rect.Left);          // 左边固定
        Assert.Equal(305, r.Rect.Right);
        Assert.Equal(205, r.Rect.Width);
        Assert.Equal(new[] { 305.0 }, r.VerticalGuides);
    }

    [Fact]
    public void 缩放右边_宽度匹配他窗宽度()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right=300, Width=200
        var others = new[] { new Rect(0, 0, 205, 50) };     // 他窗宽 205 → 目标右边 = 100+205 = 305，距 5
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(205, r.Rect.Width);         // 宽与他窗相等
        Assert.Equal(305, r.Rect.Right);
    }

    [Fact]
    public void 缩放底边_对齐他窗底边()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Bottom = 300
        var others = new[] { new Rect(400, 0, 50, 303) };   // 他窗 Bottom = 303，距 3
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Bottom);

        Assert.Equal(100, r.Rect.Top);           // 上边固定
        Assert.Equal(303, r.Rect.Bottom);
        Assert.Equal(new[] { 303.0 }, r.HorizontalGuides);
    }

    [Fact]
    public void 缩放超阈值_不吸附()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right = 300
        var others = new[] { new Rect(0, 0, 330, 50) };     // 他窗 Right = 330，距 30 > 8
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(300, r.Rect.Right);
        Assert.Empty(r.VerticalGuides);
    }

    [Fact]
    public void 缩放结果不小于最小尺寸()
    {
        var proposed = new Rect(100, 100, 10, 200);         // 宽仅 10 < MinSize(40)
        var r = StickyDesktopService.SnapResize(proposed, None, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(40, r.Rect.Width);          // 夹到最小尺寸
    }

    [Fact]
    public void 缩放宽高自定义阈值内吸附()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right = 300
        var others = new[] { new Rect(0, 0, 310, 50) };     // 他窗 Right = 310，距 10
        // 阈值 8 不吸附
        var tight = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right, 8);
        Assert.Equal(300, tight.Rect.Right);
        // 阈值 12 吸附
        var loose = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right, 12);
        Assert.Equal(310, loose.Rect.Right);
    }
}
