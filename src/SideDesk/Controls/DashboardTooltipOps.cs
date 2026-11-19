using System;
using System.Windows;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 数据看板项悬停 tooltip（#888）：显示「最后更新时间：yyyy-MM-dd HH:mm:ss」。
/// 独立成类而非宿主 partial：NativeModePanel 聚合行数被门禁冻结，新逻辑不占其预算，且可单测。
/// 时间戳是运行期数据（DataDashboardItem.LastUpdated，由轮询服务/变量集重算打戳），
/// 每次悬停经 ToolTipOpening 现算，无需订阅；引用项（RefVarKey）解析到被引用项的时间戳。
/// </summary>
internal static class DashboardTooltipOps
{
    /// <summary>给看板 cell 挂悬停 tooltip：先赋初值保证 ToolTipOpening 可触发，此后每次悬停现算</summary>
    public static void Attach(FrameworkElement cell, DataDashboardItem item)
    {
        cell.ToolTip = BuildText(ResolveLastUpdated(item));
        cell.ToolTipOpening += (_, _) => cell.ToolTip = BuildText(ResolveLastUpdated(item));
    }

    /// <summary>tooltip 文本：本次运行尚未更新显示「尚未更新」（与值的 "--" 占位区分，避免误读为时间戳丢失）</summary>
    public static string BuildText(DateTime? lastUpdated) =>
        lastUpdated == null
            ? Framework.Lang.T("data.notYetUpdated")
            : Framework.Lang.TF("data.lastUpdatedAt", lastUpdated.Value.ToString("yyyy-MM-dd HH:mm:ss"));

    private static DateTime? ResolveLastUpdated(DataDashboardItem item) =>
        (string.IsNullOrEmpty(item.RefVarKey)
            ? item
            : Composition.AppContainer.Resolve<Services.DataPollingService>().FindItemByVarKey(item.RefVarKey) ?? item).LastUpdated;
}