namespace SideDesk.Models;

/// <summary>
/// <see cref="PanelItem"/> 的「AGENT 任务跟踪」分片（#877）。
///
/// <para>单开一片而不是并进主文件：主文件在**文件行数冻结**名单里（ADR-0011 只减不增），
/// 与既有 <c>WindowConfig.LiveScreenshot.cs</c> 同款做法——新领域的新字段落在新分片，主文件零增长。</para>
/// </summary>
public partial class PanelItem
{
    /// <summary>
    /// AGENT 卡片：勾选跟踪的项目键列表（<c>平台id:项目路径</c>，见 Services.AgentWatchService.ProjectKey）。
    /// null = 未配置（显示全部项目，兼容存量卡片）；空列表 = 一个都不跟踪（卡片给空态提示）。
    /// </summary>
    public List<string>? AgentTracked { get; set; }
}