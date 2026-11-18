using System.Collections;
using System.Windows;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 单卡定向刷新（#883）的纯操作：按 Id 找面板、在容器里原位替换 widget。
/// 独立成类而非宿主 partial：NativeModePanel 聚合行数被门禁冻结，新逻辑不占其预算，且可单测。
/// </summary>
internal static class PanelRefreshOps
{
    /// <summary>按 Id 查找面板（顶层或分组内子面板）；未找到返回 null。</summary>
    public static PanelItem? FindById(WindowConfig? config, string panelId)
    {
        if (config == null || string.IsNullOrEmpty(panelId)) return null;
        foreach (var p in config.Panels)
        {
            if (p.Id == panelId) return p;
            if (p.Type == PanelType.Group && p.ChildPanels != null)
                foreach (var c in p.ChildPanels)
                    if (c.Id == panelId) return c;
        }
        return null;
    }

    /// <summary>
    /// 在各容器里找 Tag==panelId 的旧 widget，以 build() 结果原位替换（保持兄弟顺序与滚动位置）。
    /// 未找到或构建失败返回 false（调用方兜底全量重绘）；build 至多调用一次。
    /// </summary>
    public static bool SwapInPlace(string panelId, Func<UIElement?> build, params IList[] containers)
    {
        foreach (var container in containers)
        {
            for (var i = 0; i < container.Count; i++)
            {
                if (container[i] is not FrameworkElement fe || fe.Tag as string != panelId) continue;
                var fresh = build();
                if (fresh == null) return false;
                // WPF UIElementCollection 索引器拒绝覆盖已占用槽位（#885），须先断开旧子级再插入
                container.RemoveAt(i);
                container.Insert(i, fresh);
                return true;
            }
        }
        return false;
    }
}