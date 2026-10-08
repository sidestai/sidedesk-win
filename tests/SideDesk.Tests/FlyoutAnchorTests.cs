using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// FlyoutAnchor 贴靠几何纯逻辑（#466/#471）：三变体统一后的锚点契约——
/// 外缘/内缘皆以悬停展开的不动侧为基准（展开不改变浮窗落点），
/// 气泡让位叠侧栏推荐窗只在投影重叠时发生。
/// </summary>
public class FlyoutAnchorTests
{
    // ---------- OverlayLeft（叠侧栏变体：贴屏幕外缘向内延伸，#471） ----------

    [Fact]
    public void 叠侧栏左缘_左停靠贴外缘加间距()
        => Assert.Equal(4, FlyoutAnchor.OverlayLeft(DockEdge.Left, 0, 105, 180, 4));

    [Fact]
    public void 叠侧栏左缘_右停靠贴外缘减窗宽()
        => Assert.Equal(896, FlyoutAnchor.OverlayLeft(DockEdge.Right, 975, 105, 180, 4));

    [Fact]
    public void 叠侧栏左缘_悬停展开不漂移()
    {
        // 左停靠展开：Left 不变 → 外缘不变 → 落点不变
        Assert.Equal(4, FlyoutAnchor.OverlayLeft(DockEdge.Left, 0, 200, 180, 4));
        // 右停靠展开：外缘固定（Left+Width 恒等于外缘）→ 落点不变
        Assert.Equal(896, FlyoutAnchor.OverlayLeft(DockEdge.Right, 880, 200, 180, 4));
    }

    // ---------- BubbleLeftAvoiding（气泡让位，#471） ----------

    [Fact]
    public void 气泡让位_无推荐窗时原位()
        => Assert.Equal(111, FlyoutAnchor.BubbleLeftAvoiding(
            DockEdge.Left, 111, 280, 6, overlayVisible: false, overlayLeft: 0, overlayWidth: 0));

    [Fact]
    public void 气泡让位_左停靠推到推荐窗内侧()
    {
        // 推荐窗 4~184（叠侧栏向内延伸），气泡首选 111 与之重叠 → 推到 184+6=190
        Assert.Equal(190, FlyoutAnchor.BubbleLeftAvoiding(
            DockEdge.Left, 111, 280, 6, overlayVisible: true, overlayLeft: 4, overlayWidth: 180));
    }

    [Fact]
    public void 气泡让位_右停靠推到推荐窗内侧()
    {
        // 推荐窗 896~1076；气泡首选 689（右缘 969 与推荐窗重叠）→ 右缘让到 896-6=890 → 左缘 610
        Assert.Equal(610, FlyoutAnchor.BubbleLeftAvoiding(
            DockEdge.Right, 689, 280, 6, overlayVisible: true, overlayLeft: 896, overlayWidth: 180));
    }

    [Fact]
    public void 气泡让位_无投影重叠时原位()
    {
        // 推荐窗在另一位置（如被拖到别处、或几何上不相交）：气泡不挪
        Assert.Equal(400, FlyoutAnchor.BubbleLeftAvoiding(
            DockEdge.Left, 400, 280, 6, overlayVisible: true, overlayLeft: 4, overlayWidth: 180));
        Assert.Equal(200, FlyoutAnchor.BubbleLeftAvoiding(
            DockEdge.Right, 200, 280, 6, overlayVisible: true, overlayLeft: 896, overlayWidth: 180));
    }
}
