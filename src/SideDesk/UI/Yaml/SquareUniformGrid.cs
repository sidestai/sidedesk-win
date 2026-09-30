using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SideDesk.UI.Yaml;

/// <summary>
/// <see cref="Repeat"/> 的**方形铺排**容器（<c>squareCells: true</c> 时替代 UniformGrid）：
/// 列距始终 = 可用宽 / 列数（平分全宽，与表头等宽列逐列对齐），每格内取一个
/// 边长 = min(列距, CellCap) 的**正方形内容区**（在列距内水平居中），子元素在其中拉伸填充。
///
/// <para>为什么不用 UniformGrid：它的行高来自子元素期望高（或可用高均分），与列宽无关
/// ——「格子是正方形」这个几何约束它表达不了。ADR-0017 §1 定了布局运算归宿主/渲染器、
/// YAML 不做运算，本类就是那笔运算的落点（月度热力图旧实现 SizeChanged 里的
/// <c>clamp(w/7 − margin×2, …, MaxCell)</c> 是同一笔）。</para>
///
/// <para>CellCap 的语义是**格子内容区（含子元素 margin）的边长上限**，对应旧实现的
/// MaxCell：旧版封顶的是内容（26 + 2×2 margin），列距从不封顶，所以宽卡上格子缩在
/// 各列正中、行距不再随列距变大 —— 本类保持同一行为（纵向步进用内容边长，不用列距）。
/// CellCap &lt;= 0 = 不封顶（窄卡收缩语义不变）。</para>
/// </summary>
internal sealed class SquareUniformGrid : UniformGrid
{
    /// <summary>格子内容边长上限（含子元素 margin）；0 = 不限</summary>
    internal double CellCap { get; set; }

    /// <summary>给定可用宽时的内容边长（列距与上限取小）</summary>
    private double Side(double availableWidth)
    {
        var pitch = availableWidth / Math.Max(1, Columns);
        return CellCap > 0 && CellCap < pitch ? CellCap : pitch;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var cols = Math.Max(1, Columns);
        var rows = (InternalChildren.Count + cols - 1) / cols;

        if (double.IsInfinity(constraint.Width) && CellCap <= 0)
        {
            // 无宽约束也不封顶（理论路径：Repeat 塞进横向滚动的容器）——
            // 退回子元素期望的最大边，与 UniformGrid 的兜底一致
            var max = 0.0;
            foreach (UIElement c in InternalChildren)
            {
                c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                max = Math.Max(max, Math.Max(c.DesiredSize.Width, c.DesiredSize.Height));
            }
            return new Size(max * cols, max * rows);
        }

        var side = double.IsInfinity(constraint.Width) ? CellCap : Side(constraint.Width);
        foreach (UIElement c in InternalChildren)
            c.Measure(new Size(side, side));
        var width = double.IsInfinity(constraint.Width) ? side * cols : constraint.Width;
        return new Size(width, side * rows);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cols = Math.Max(1, Columns);
        var pitch = finalSize.Width / cols;
        var side = CellCap > 0 && CellCap < pitch ? CellCap : pitch;
        var inset = (pitch - side) / 2;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var col = i % cols;
            var row = i / cols;
            InternalChildren[i].Arrange(new Rect(col * pitch + inset, row * side, side, side));
        }
        return finalSize;
    }
}

/// <summary>
/// Repeat 的列容器选型/换装（自 <see cref="UiRenderer.RenderRepeat"/> 拆出 —— 该文件在
/// 巨类基线上只减不增）。字面列数在渲染时 <see cref="Apply"/> 一次；绑定列数每次
/// Rebuild 重解析后再 Apply。squareCells 时列容器是 <see cref="SquareUniformGrid"/>，
/// 否则 UniformGrid；columns ≤ 0 是线性排列（squareCells 缺 columns 会记日志 —— 它只在等宽列里有意义）。
/// </summary>
internal sealed class RepeatColumnHost
{
    private readonly bool _square;
    private readonly double _cellCap;
    private readonly string _orientation;
    private readonly string _here;
    private readonly Action<string> _log;

    internal RepeatColumnHost(bool square, double cellCap, string orientation, string here, Action<string> log)
    {
        _square = square;
        _cellCap = cellCap;
        _orientation = orientation;
        _here = here;
        _log = log;
    }

    /// <summary>当前列容器（初值线性；Apply 按需换装）</summary>
    internal Panel Current { get; private set; } = new StackPanel();

    private Panel Make(int columns)
    {
        if (columns <= 0)
        {
            if (_square) _log($"{_here}.squareCells 需要配合 columns（方形铺排只在等宽列里生效）—— 已按线性排列处理");
            return new StackPanel { Orientation = _orientation == "horizontal"
                ? Orientation.Horizontal : Orientation.Vertical };
        }
        return _square
            ? new SquareUniformGrid { Columns = columns, CellCap = _cellCap }
            : new UniformGrid { Columns = columns };
    }

    /// <summary>换容器并把已有孩子搬过去（孩子随后立刻被重建覆盖，搬运只为容器切换时不出空档）</summary>
    private void Swap(int columns)
    {
        var old = Current;
        Current = Make(columns);
        foreach (UIElement c in old.Children) Current.Children.Add(c);
    }

    /// <summary>
    /// 应用列数：容器已是目标类型只改列数，否则换装。绑定路径的**首渲染**（Current 尚是
    /// StackPanel）也走这里 —— 旧实现的条件 <c>panel is UniformGrid &amp;&amp; Columns != cols</c>
    /// 在首渲染时永不命中，是个潜伏缺陷（绑定列数第一帧按线性渲染，数据看板首帧少列）。
    /// </summary>
    internal void Apply(int columns)
    {
        if (columns > 0)
        {
            if (_square) { if (Current is SquareUniformGrid sq) { sq.Columns = columns; return; } }
            else if (Current is UniformGrid g) { g.Columns = columns; return; }
            Swap(columns);
        }
        else if (Current is not StackPanel)
        {
            Swap(0);
        }
    }
}
