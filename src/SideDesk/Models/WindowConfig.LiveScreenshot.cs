namespace SideDesk.Models;

/// <summary>
/// <see cref="PanelItem"/> 的「实时截屏」分片（#860）。
///
/// <para>单开一片而不是并进主文件：主文件在**文件行数冻结**名单里（ADR-0011 只减不增），
/// 与既有 <c>WindowConfig.ModuleUi.cs</c> 同款做法——新领域的新字段落在新分片，主文件零增长。</para>
/// </summary>
public partial class PanelItem
{
    /// <summary>实时截屏卡片：截取区域列表（每行一个区域：目标窗口 + 相对矩形）。</summary>
    public List<LiveShotRegion>? LiveShotItems { get; set; }
}
