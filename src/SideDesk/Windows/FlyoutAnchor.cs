using System;

namespace SideDesk;

/// <summary>
/// 浮窗贴靠锚点计算（#466）。独立于 <see cref="AppBarWindow"/>（该类聚合行数已贴着 1000 冻结线，
/// 贴靠几何自成一域不该再进它的预算）：一切「贴着侧栏弹出的浮窗」以侧栏**收缩态**朝向屏幕内侧的
/// 边缘为基准——悬停展开只改视觉 Width，贴屏外缘不动，按实时 Width 贴靠会在展开期间偏出
/// (ExpandedWidth − AppBarWidth)，侧栏一收回浮窗与侧栏之间裂开一道缝。
/// </summary>
internal static class FlyoutAnchor
{
    /// <summary>侧栏收缩态朝向屏幕内侧的那条边（DIP）：左停靠以 Left 为不动侧、右停靠以外缘为不动侧。</summary>
    internal static double CollapsedInnerEdge(DockEdge side, double left, double width, double appBarWidth)
        => side == DockEdge.Left ? left + appBarWidth : left + width - appBarWidth;

    /// <summary>贴靠浮窗的左边缘（DIP）：左停靠贴内缘向右延伸、右停靠自内缘再左移浮窗宽。</summary>
    internal static double FlyoutLeft(DockEdge side, double left, double width, double appBarWidth, double flyoutWidth)
        => CollapsedInnerEdge(side, left, width, appBarWidth) - (side == DockEdge.Left ? 0 : flyoutWidth);

    /// <summary>侧栏贴屏幕外缘的那条边（DIP）——悬停展开的不动侧，与内缘对偶（#471）。</summary>
    internal static double OuterEdge(DockEdge side, double left, double width)
        => side == DockEdge.Left ? left : left + width;

    /// <summary>叠侧栏浮窗的左缘（DIP，#471）：贴屏幕外缘、叠在侧栏条上向屏幕内延伸
    /// （推荐浮窗形态，宽度可大于侧栏条）。贴外缘天然不受悬停展开影响（外缘即不动侧）。</summary>
    internal static double OverlayLeft(DockEdge side, double left, double width, double overlayWidth, double gap)
    {
        double outer = OuterEdge(side, left, width);
        return side == DockEdge.Left ? outer + gap : outer - overlayWidth - gap;
    }

    /// <summary>气泡让位叠侧栏浮窗后的左缘（DIP，#471）：同栏共存时短命的气泡避开
    /// 长命推荐浮窗的屏幕内侧投影（横向错开；无推荐窗或无投影重叠时原位）。</summary>
    internal static double BubbleLeftAvoiding(DockEdge side, double preferredLeft, double bubbleWidth, double gap,
        bool overlayVisible, double overlayLeft, double overlayWidth)
    {
        if (!overlayVisible) return preferredLeft;
        return side == DockEdge.Left
            ? Math.Max(preferredLeft, overlayLeft + overlayWidth + gap)
            : Math.Min(preferredLeft, overlayLeft - bubbleWidth - gap);
    }
}
