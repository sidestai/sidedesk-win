using System.Collections.Generic;
using System.Windows;
using SideDesk.Controls;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 行项拖拽调序基元（#840/#845）的落点判据与移动语义。
///
/// <para>钉住两件容易回归的事：① <see cref="RowDragSort.InsertIndexAt"/> 的「插到第几行之前」在
/// 竖向流（便签/待办/列表模式的快捷组）与网格流（多列快捷组）下的边界取值；
/// ② <see cref="RowDragSort.Move"/> 的落点索引是<b>移动前</b>的索引空间（往后拖要减一），
/// 且原地落下不动 —— 这两点是「拖到哪就落到哪」的全部数学，WPF 事件那层无法单测。</para>
/// </summary>
public class RowDragSortTests
{
    // 竖向三行：y = 0..20 / 20..40 / 40..60
    private static readonly Rect[] Vertical =
    {
        new(0, 0, 100, 20),
        new(0, 20, 100, 20),
        new(0, 40, 100, 20),
    };

    // 2×2 网格：单元格 50×20，两视觉行之间留 5px 行距（快捷组网格模式即此形态）
    private static readonly Rect[] Grid2X2 =
    {
        new(0, 0, 50, 20),
        new(50, 0, 50, 20),
        new(0, 25, 50, 20),
        new(50, 25, 50, 20),
    };

    [Theory]
    [InlineData(50, -5, 0)]    // 首行之上 → 插到最前
    [InlineData(50, 3, 0)]     // 首行上半 → 插到它之前
    [InlineData(50, 15, 1)]    // 首行下半 → 插到它之后
    [InlineData(50, 20, 1)]    // 恰在中线 → 归后一行（判据是 pos < 中线才算前，与卡片级 GetPanelDrop 同口径）
    [InlineData(50, 35, 2)]
    [InlineData(50, 55, 3)]    // 末行下半 → 插到末尾
    [InlineData(50, 999, 3)]   // 全部行之下 → 末尾
    public void 竖向流按行中线取插入位(double x, double y, int expected) =>
        Assert.Equal(expected, RowDragSort.InsertIndexAt(Vertical, new Point(x, y), verticalFlow: true));

    [Theory]
    [InlineData(10, 5, 0)]     // 首格左半 → 最前
    [InlineData(40, 5, 1)]     // 首格右半 → 插到第二格之前
    [InlineData(60, 5, 1)]     // 第二格左半
    [InlineData(95, 5, 2)]     // 第二格右半 → 换行处（= 第三格之前）
    [InlineData(10, 30, 2)]    // 第三格左半
    [InlineData(95, 30, 4)]    // 末格右半 → 末尾
    [InlineData(10, 22, 2)]    // 两视觉行之间的行距 → 下一行行首（等价于上一行行尾）
    [InlineData(10, 999, 4)]   // 网格之下 → 末尾
    [InlineData(10, -5, 0)]    // 网格之上 → 最前
    public void 网格流先按视觉行再按列中线取插入位(double x, double y, int expected) =>
        Assert.Equal(expected, RowDragSort.InsertIndexAt(Grid2X2, new Point(x, y), verticalFlow: false));

    [Fact]
    public void 空行集落点恒为零() =>
        Assert.Equal(0, RowDragSort.InsertIndexAt(new Rect[0], new Point(10, 10), verticalFlow: true));

    [Fact]
    public void 往后拖落点索引要减一()
    {
        var list = new List<string> { "a", "b", "c", "d" };
        RowDragSort.Move(list, 0, 3);            // 把 a 插到 c 之前（移动前索引 3）
        Assert.Equal(new[] { "b", "c", "a", "d" }, list);
    }

    [Fact]
    public void 往前拖落点索引不偏移()
    {
        var list = new List<string> { "a", "b", "c", "d" };
        RowDragSort.Move(list, 3, 1);            // 把 d 插到 b 之前
        Assert.Equal(new[] { "a", "d", "b", "c" }, list);
    }

    [Theory]
    [InlineData(1, 1)]         // 插到自己之前 = 原位
    [InlineData(1, 2)]         // 插到自己之后 = 原位
    [InlineData(2, 99)]        // 末项移到末尾 = 原位（越界先夹到 Count）
    public void 原地落下不改顺序(int from, int insertBefore)
    {
        var list = new List<string> { "a", "b", "c" };
        RowDragSort.Move(list, from, insertBefore);
        Assert.Equal(new[] { "a", "b", "c" }, list);
    }

    [Fact]
    public void 落点夹到合法区间()
    {
        var list = new List<string> { "a", "b", "c" };
        RowDragSort.Move(list, 0, -5);           // 夹到 0 = 原位
        Assert.Equal(new[] { "a", "b", "c" }, list);
        RowDragSort.Move(list, 0, 99);           // 夹到 Count = 移到末尾
        Assert.Equal(new[] { "b", "c", "a" }, list);
    }

    [Fact]
    public void 源索引越界不动列表()
    {
        var list = new List<string> { "a", "b" };
        RowDragSort.Move(list, -1, 0);
        RowDragSort.Move(list, 5, 0);
        Assert.Equal(new[] { "a", "b" }, list);
    }

    [Fact]
    public void 目标容器行序独立于源容器()
    {
        // 跨容器（快捷组跨组）移动的口径：Payload.From 属于源容器，Drop.InsertIndex 属于目标容器，
        // 两者不可混用。这里钉住「目标只有两行时落点最大为 2」= 追加到目标末尾。
        var target = new[] { new Rect(0, 0, 100, 20), new Rect(0, 20, 100, 20) };
        Assert.Equal(2, RowDragSort.InsertIndexAt(target, new Point(50, 500), verticalFlow: true));
    }
}
