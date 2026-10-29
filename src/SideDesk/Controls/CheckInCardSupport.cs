using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 「打卡」卡片的顺序辅助：SortIndex 重排。原为 <c>NativeModePanel.CheckIn.cs</c> 的私有静态方法，
/// 随 #845 拆出——那个分片受 <c>check-ui-decoupling</c> 巨类冻结，加行拖拽接线前须先把纯函数挪走腾额度。
/// </summary>
internal static class CheckInCardSupport
{
    /// <summary>按当前列表顺序重排 SortIndex（0..n-1），随行 content 持久化与云同步。</summary>
    public static void ReindexCheckIn(PanelItem panel)
    {
        if (panel.CheckInItems == null) return;
        for (int i = 0; i < panel.CheckInItems.Count; i++)
            panel.CheckInItems[i].SortIndex = i;
    }
}
