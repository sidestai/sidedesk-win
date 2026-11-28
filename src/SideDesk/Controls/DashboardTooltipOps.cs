using System;
using System.Windows;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 数据看板项悬停 tooltip：显示最后更新时间，取数异常时附错误码与手动处理提示。
/// 独立成类而非宿主 partial：NativeModePanel 聚合行数被门禁冻结，新逻辑不占其预算，且可单测。
/// 时间戳与错误码都是运行期数据，每次悬停经 ToolTipOpening 现算，无需订阅；
/// 引用项（RefVarKey）解析到被引用项的状态。
/// </summary>
internal static class DashboardTooltipOps
{
    /// <summary>给看板 cell 挂悬停 tooltip：先赋初值保证 ToolTipOpening 可触发，此后每次悬停现算</summary>
    public static void Attach(FrameworkElement cell, DataDashboardItem item)
    {
        cell.ToolTip = BuildItemText(item);
        cell.ToolTipOpening += (_, _) => cell.ToolTip = BuildItemText(item);
    }

    /// <summary>tooltip 文本：本次运行尚未更新显示「尚未更新」（与值的 "--" 占位区分，避免误读为时间戳丢失）</summary>
    public static string BuildText(DateTime? lastUpdated) =>
        lastUpdated == null
            ? Framework.Lang.T("data.notYetUpdated")
            : Framework.Lang.TF("data.lastUpdatedAt", lastUpdated.Value.ToString("yyyy-MM-dd HH:mm:ss"));

    public static string BuildItemText(DataDashboardItem item)
    {
        var display = ResolveDisplay(item);
        var text = BuildText(display.LastUpdated);
        if (string.IsNullOrEmpty(display.LastError)) return text;
        return text + "\n" + Framework.Lang.T("common.failedToFetch") + ": " + display.LastError
            + "\n" + Framework.Lang.T("data.clickToOpenPageAndFix");
    }

    private static DataDashboardItem ResolveDisplay(DataDashboardItem item) =>
        string.IsNullOrEmpty(item.RefVarKey)
            ? item
            : Composition.AppContainer.Resolve<Services.DataPollingService>().FindItemByVarKey(item.RefVarKey) ?? item;
}