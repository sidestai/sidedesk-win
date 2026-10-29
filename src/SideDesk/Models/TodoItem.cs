namespace SideDesk.Models;

/// <summary>
/// 今日待办项（原在 <c>WindowConfig.cs</c> 的模型杂集里，随 #845 加手工序字段时拆出 —— 该文件受
/// check-ui-decoupling [1] 巨类冻结，「先拆再加」）。
/// </summary>
public class TodoItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Text { get; set; } = "";
    public string Description { get; set; } = "";  // 详细内容/备注
    public bool IsDone { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? DueTime { get; set; }               // 任务时间（可选）
    public int RemindBeforeMinutes { get; set; } = -1;   // 提前多少分钟提醒；-1=不提醒，0=准时
    public bool Reminded { get; set; } = false;          // 是否已提醒（防重复）
    /// <summary>
    /// 手工排序序号（1..n；0 = 从未拖过）。非 0 时在「未完成在前」分组内接管显示序，
    /// 判据见 <see cref="ManualOrder"/>（#845）。
    /// </summary>
    public int SortIndex { get; set; }
}
