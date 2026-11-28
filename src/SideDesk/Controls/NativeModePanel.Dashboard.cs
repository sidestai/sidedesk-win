using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// NativeModePanel 数据看板模板消费链路：按模板生效点位展开为看板数据项。
/// 从 NativeModePanel.xaml.cs 拆出的 partial（ADR-0011 巨类只减不增）。
/// </summary>
public partial class NativeModePanel
{
    /// <summary>按模板生效数据点位展开为数据项列表（多点位模板=同卡片内多个数据项；旧单点位模板=1 个）</summary>
    private static List<DataDashboardItem> BuildDashboardItemsFromTemplate(Models.DataTemplate tpl)
    {
        var points = tpl.EffectiveSelectors;
        var items = new List<DataDashboardItem>(points.Count);
        // 同一次模板实例化 = 同一个看板：全部数据点共享分组ID，自动开窗时共用一个 --new-window 窗口（多 tab）
        var groupId = System.Guid.NewGuid().ToString();
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            items.Add(new DataDashboardItem
            {
                DashboardGroupId = groupId,
                // 显示名=模板名（多点加序号）；变量名仅作技术标识不进标题
                Label = points.Count == 1 ? tpl.Name : $"{tpl.Name} · {i + 1}",
                TemplateId = tpl.Id,
                VarKey = string.IsNullOrEmpty(p.VarKey) ? null : p.VarKey,
                TargetUrl = string.IsNullOrEmpty(p.TargetUrl) ? tpl.TargetUrl : p.TargetUrl,
                Selector = p.Selector,
                SelectorType = p.SelectorType,
                RefreshIntervalSeconds = p.RefreshIntervalSeconds >= 5 ? p.RefreshIntervalSeconds : 60,
                ExtractRegex = string.IsNullOrEmpty(p.ExtractRegex) ? null : p.ExtractRegex,
                ExtractFormat = string.IsNullOrEmpty(p.ExtractFormat) ? null : p.ExtractFormat,
                // 模板级看板显示内容格式套用到每个数据项（空/0/false=默认）
                ValueFormat = string.IsNullOrEmpty(tpl.ValueFormat) ? null : tpl.ValueFormat,
                LabelColor = tpl.LabelColor,
                LabelFontSize = tpl.LabelFontSize,
                LabelBold = tpl.LabelBold,
                ValueColor = tpl.ValueColor,
                ValueFontSize = tpl.ValueFontSize,
                ValueBold = tpl.ValueBold,
                HorizontalAlignment = tpl.HorizontalAlignment,
                BrowserId = tpl.DefaultBrowserId,
                ProfileId = tpl.DefaultProfileId,
                Value = "--"
            });
        }
        return items;
    }
}
