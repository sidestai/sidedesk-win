using System.Collections.Generic;
using System.Windows;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 桌面便签磁吸对齐纯几何 <see cref="StickyDesktopService.SnapMove"/> / <see cref="StickyDesktopService.SnapResize"/>
/// 的契约测试。钉住四件事：① 无参照窗时原样返回；② 边/中线在阈值内就近吸附落位；
/// ③ 超阈值不吸附；④ 缩放支持「边对齐」与「宽/高相等」两种吸附，且结果不小于最小尺寸。
/// 纯函数不碰 UI，无需 STA 线程。（#478：吸附只落位、不输出参考线，故函数直接返回 <see cref="Rect"/>。）
/// </summary>
public class StickyDesktopSnapTests
{
    private static readonly Rect[] None = System.Array.Empty<Rect>();

    // ---------- SnapMove ----------

    [Fact]
    public void 无参照窗_原样返回()
    {
        var moving = new Rect(100, 100, 200, 200);
        var r = StickyDesktopService.SnapMove(moving, None);

        Assert.Equal(moving, r);
    }

    [Fact]
    public void 右边就近吸附他窗左边_位移对齐()
    {
        var moving = new Rect(100, 100, 200, 200);          // Right = 300
        var others = new[] { new Rect(305, 500, 100, 100) }; // 他窗 Left = 305，相距 5 ≤ 8
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(105, r.Left);          // 右移 5 使 Right 对齐 305
        Assert.Equal(305, r.Right);
        Assert.Equal(100, r.Top);           // Y 方向相距远，不吸附
    }

    [Fact]
    public void 超出阈值_不吸附()
    {
        var moving = new Rect(100, 100, 200, 200);          // Right = 300
        var others = new[] { new Rect(320, 500, 100, 100) }; // 他窗 Left = 320，相距 20 > 8
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(100, r.Left);
    }

    [Fact]
    public void 中线对中线_就近吸附()
    {
        var moving = new Rect(10, 0, 100, 100);             // CX = 60
        var others = new[] { new Rect(0, 300, 124, 100) };  // 他窗 CX = 62，相距 2（比任何边都近）
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(12, r.Left);          // 右移 2 使 CX 对齐 62
        Assert.Equal(62, r.Left + r.Width / 2);
    }

    [Fact]
    public void 水平垂直同时吸附()
    {
        var moving = new Rect(100, 100, 200, 200);           // Right=300, Bottom=300
        var others = new[] { new Rect(303, 304, 50, 50) };   // Left=303(距3), Top=304(距4)
        var r = StickyDesktopService.SnapMove(moving, others);

        Assert.Equal(103, r.Left);
        Assert.Equal(104, r.Top);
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

        Assert.Equal(103, r.Left);          // 吸附到 303（距 3），而非 307（距 7）
    }

    // ---------- SnapResize ----------

    [Fact]
    public void 缩放右边_对齐他窗右边()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right = 300
        var others = new[] { new Rect(0, 0, 305, 50) };     // 他窗 Right = 305，距 5
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(100, r.Left);          // 左边固定
        Assert.Equal(305, r.Right);
        Assert.Equal(205, r.Width);
    }

    [Fact]
    public void 缩放右边_宽度匹配他窗宽度()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right=300, Width=200
        var others = new[] { new Rect(0, 0, 205, 50) };     // 他窗宽 205 → 目标右边 = 100+205 = 305，距 5
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(205, r.Width);         // 宽与他窗相等
        Assert.Equal(305, r.Right);
    }

    [Fact]
    public void 缩放底边_对齐他窗底边()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Bottom = 300
        var others = new[] { new Rect(400, 0, 50, 303) };   // 他窗 Bottom = 303，距 3
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Bottom);

        Assert.Equal(100, r.Top);           // 上边固定
        Assert.Equal(303, r.Bottom);
    }

    [Fact]
    public void 缩放超阈值_不吸附()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right = 300
        var others = new[] { new Rect(0, 0, 330, 50) };     // 他窗 Right = 330，距 30 > 8
        var r = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(300, r.Right);
    }

    [Fact]
    public void 缩放结果不小于最小尺寸()
    {
        var proposed = new Rect(100, 100, 10, 200);         // 宽仅 10 < MinSize(40)
        var r = StickyDesktopService.SnapResize(proposed, None, StickyDesktopService.SnapEdges.Right);

        Assert.Equal(40, r.Width);          // 夹到最小尺寸
    }

    [Fact]
    public void 缩放宽高自定义阈值内吸附()
    {
        var proposed = new Rect(100, 100, 200, 200);        // Right = 300
        var others = new[] { new Rect(0, 0, 310, 50) };     // 他窗 Right = 310，距 10
        // 阈值 8 不吸附
        var tight = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right, 8);
        Assert.Equal(300, tight.Right);
        // 阈值 12 吸附
        var loose = StickyDesktopService.SnapResize(proposed, others, StickyDesktopService.SnapEdges.Right, 12);
        Assert.Equal(310, loose.Right);
    }

    // ---------- 屏幕边 / 侧栏边（工作区）磁吸 ----------

    [Fact]
    public void 移动_左边吸附屏幕左边()
    {
        var screen = new Rect(0, 0, 1920, 1080);
        var moving = new Rect(5, 400, 200, 200);   // Left=5，距屏幕左 5 ≤ 8
        var r = StickyDesktopService.SnapMove(moving, None, screen: screen);

        Assert.Equal(0, r.Left);                  // 吸到屏幕左边
        Assert.Equal(400, r.Top);                 // Y 方向远离上下边，不动
    }

    [Fact]
    public void 移动_右边吸附侧栏内边()
    {
        // 侧栏在右：工作区 Right=1600（侧栏内边），便签右边接近即吸附
        var screen = new Rect(0, 0, 1600, 1080);
        var moving = new Rect(1300, 300, 296, 200);   // Right=1596，距 1600 为 4 ≤ 8
        var r = StickyDesktopService.SnapMove(moving, None, screen: screen);

        Assert.Equal(1600, r.Right);              // 右边贴齐侧栏内边
        Assert.Equal(1304, r.Left);               // 整体右移 4
    }

    [Fact]
    public void 移动_不吸附屏幕正中()
    {
        var screen = new Rect(0, 0, 1000, 1000);
        var moving = new Rect(300, 300, 200, 200);   // CX=400，屏幕 CX=500，相距远；各边也远
        var r = StickyDesktopService.SnapMove(moving, None, screen: screen);

        Assert.Equal(moving, r);                  // 仅边对边，不做中线吸附 → 原样返回
    }

    [Fact]
    public void 移动_超阈值不吸附屏幕边()
    {
        var screen = new Rect(0, 0, 1920, 1080);
        var moving = new Rect(30, 400, 200, 200);   // Left=30 > 8
        var r = StickyDesktopService.SnapMove(moving, None, screen: screen);

        Assert.Equal(30, r.Left);
    }

    [Fact]
    public void 移动_他窗比屏幕边更近取他窗()
    {
        var screen = new Rect(0, 0, 1920, 1080);   // 屏幕左边 0
        var moving = new Rect(6, 400, 200, 200);   // Left=6：距屏幕左 6
        var others = new[] { new Rect(8, 300, 100, 100) };   // 他窗 Left=8，距 2（更近）
        var r = StickyDesktopService.SnapMove(moving, others, screen: screen);

        Assert.Equal(8, r.Left);                  // 取更近的他窗左对齐，而非屏幕边
    }

    [Fact]
    public void 缩放_右边吸附屏幕右边()
    {
        var screen = new Rect(0, 0, 1000, 1000);
        var proposed = new Rect(100, 100, 895, 200);   // Right=995，距屏幕右 1000 为 5 ≤ 8
        var r = StickyDesktopService.SnapResize(proposed, None, StickyDesktopService.SnapEdges.Right, screen: screen);

        Assert.Equal(100, r.Left);                // 左边固定
        Assert.Equal(1000, r.Right);
        Assert.Equal(900, r.Width);
    }

    [Fact]
    public void 缩放_底边吸附工作区下边()
    {
        var screen = new Rect(0, 0, 1920, 1040);   // 下边=任务栏上沿
        var proposed = new Rect(100, 100, 200, 936);   // Bottom=1036，距 1040 为 4
        var r = StickyDesktopService.SnapResize(proposed, None, StickyDesktopService.SnapEdges.Bottom, screen: screen);

        Assert.Equal(100, r.Top);
        Assert.Equal(1040, r.Bottom);
    }
}
