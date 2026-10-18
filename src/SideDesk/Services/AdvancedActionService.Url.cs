using System.Threading.Tasks;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// <see cref="AdvancedActionService"/> 的 URL 启动分片：对外暴露一个轻量入口，
/// 供便签超链接点击（issue #456）复用既有的浏览器/Profile/--new-window 启动逻辑，
/// 避免膨胀已冻结的主文件。
/// </summary>
public static partial class AdvancedActionService
{
    /// <summary>
    /// 用指定浏览器 / Profile 以 --new-window 打开 URL；browserId / profileId 为空则走系统默认浏览器。
    /// 复用高级项 URL 动作的完整启动链（Chromium/Firefox 参数差异、Profile→user-data-dir、Edge/默浏回退）。
    /// </summary>
    public static Task OpenUrlAsync(string url, string? browserId = null, string? profileId = null)
        => ExecuteUrlAsync(new AdvancedItemConfig
        {
            ActionType = "url",
            Url = url,
            BrowserId = browserId,
            ProfileId = profileId,
            UseAppMode = false,
        }, null);
}
