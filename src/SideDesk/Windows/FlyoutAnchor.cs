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
}
