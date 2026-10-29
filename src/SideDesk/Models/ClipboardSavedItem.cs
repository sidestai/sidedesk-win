namespace SideDesk.Models;

/// <summary>
/// 剪贴板收藏项（原在 <c>WindowConfig.cs</c> 的模型杂集里，随 #845 加手工序字段时拆出 —— 该文件受
/// check-ui-decoupling [1] 巨类冻结，「先拆再加」）。
/// </summary>
public class ClipboardSavedItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Content { get; set; } = "";
    public string ContentType { get; set; } = "Text"; // Text, Image, File
    public DateTime SavedAt { get; set; } = DateTime.Now;
    /// <summary>手工排序序号（1..n；0 = 从未拖过）。非 0 时接管显示序，判据见 <see cref="ManualOrder"/>（#845）。</summary>
    public int SortIndex { get; set; }
}
