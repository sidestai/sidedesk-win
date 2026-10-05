using System.Windows;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 桌面便签钉选（issue #300）几何解析纯函数 <see cref="StickyDesktopService.ResolveGeometry"/> 的契约测试。
/// 钉住四件事：① 未调整过尺寸 → 默认尺寸 + 级联位置（多张不完全重叠）；② 已调整过 → 还原上次位置/尺寸；
/// ③ 级联索引取模（含负数、越界回绕）；④ 结果恒夹进工作区（还原到已拔掉副屏 / 级联溢出时兜底）。
/// 纯函数不碰 UI，无需 STA 线程。
/// </summary>
public class StickyDesktopGeometryTests
{
    private const double DefaultW = 240;
    private const double DefaultH = 240;
    private const double MinSize = 40;

    private static readonly Rect Work = new(0, 0, 1920, 1040);

    [Fact]
    public void 未调整尺寸_用默认尺寸与级联起点()
    {
        var note = new StickyNote { Content = "A" };   // PinWidth/PinHeight 默认 0 → 视为未调整
        var (left, top, w, h) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 0);

        Assert.Equal(DefaultW, w);
        Assert.Equal(DefaultH, h);
        Assert.Equal(80, left);   // workArea.Left + 80 + 0*28
        Assert.Equal(80, top);
    }

    [Fact]
    public void 级联索引递增_位置按步长偏移()
    {
        var note = new StickyNote { Content = "A" };
        var (left0, top0, _, _) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 0);
        var (left1, top1, _, _) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 1);

        Assert.Equal(left0 + 28, left1);
        Assert.Equal(top0 + 28, top1);
    }

    [Fact]
    public void 级联索引取模_越界回绕且负数归正()
    {
        var note = new StickyNote { Content = "A" };
        // cascadeIndex=8 → i=0，回到起始级联位置（与 0 同）
        var (leftWrap, _, _, _) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 8);
        var (left0, _, _, _) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 0);
        Assert.Equal(left0, leftWrap);

        // 负索引也归正：-1 → i=7 → left = 80 + 7*28 = 276
        var (leftNeg, _, _, _) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: -1);
        Assert.Equal(80 + 7 * 28, leftNeg);
    }

    [Fact]
    public void 已调整尺寸_还原上次位置与尺寸()
    {
        var note = new StickyNote
        {
            Content = "A",
            PinLeft = 500,
            PinTop = 400,
            PinWidth = 300,
            PinHeight = 200,
        };
        var (left, top, w, h) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 3);

        Assert.Equal(300, w);
        Assert.Equal(200, h);
        Assert.Equal(500, left);   // 还原上次位置，级联索引被忽略
        Assert.Equal(400, top);
    }

    [Fact]
    public void 仅单边达标_尺寸取达标边与默认边_位置走级联()
    {
        // 只有宽度 >= MinSize、高度未调整：w 用记录值、h 用默认；因未「双边达标」→ 位置走级联而非还原
        var note = new StickyNote { Content = "A", PinWidth = 300, PinHeight = 0, PinLeft = 999, PinTop = 999 };
        var (left, top, w, h) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 0);

        Assert.Equal(300, w);
        Assert.Equal(DefaultH, h);
        Assert.Equal(80, left);   // 级联起点，而非记录的 999
        Assert.Equal(80, top);
    }

    [Fact]
    public void 还原到工作区外_夹回可见范围()
    {
        // 模拟便签曾定位在已拔掉的副屏：left+w 与 top+h 都越界 → 夹回工作区内
        var note = new StickyNote
        {
            Content = "A",
            PinLeft = 1800,
            PinTop = 1000,
            PinWidth = 300,
            PinHeight = 200,
        };
        var (left, top, w, h) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 0);

        Assert.Equal(300, w);
        Assert.Equal(200, h);
        Assert.Equal(Work.Right - w - 20, left);    // 1920-300-20 = 1600
        Assert.Equal(Work.Bottom - h - 20, top);    // 1040-200-20 = 820
        Assert.True(left >= Work.Left && left + w <= Work.Right + 1e-6);
        Assert.True(top >= Work.Top && top + h <= Work.Bottom + 1e-6);
    }

    [Fact]
    public void 记录位置为负_夹回工作区左上内边距()
    {
        var note = new StickyNote
        {
            Content = "A",
            PinLeft = -500,
            PinTop = -500,
            PinWidth = MinSize,     // 恰好达标（边界值）
            PinHeight = MinSize,
        };
        var (left, top, w, h) = StickyDesktopService.ResolveGeometry(note, Work, cascadeIndex: 0);

        Assert.Equal(MinSize, w);
        Assert.Equal(MinSize, h);
        Assert.Equal(Work.Left + 20, left);
        Assert.Equal(Work.Top + 20, top);
    }
}
