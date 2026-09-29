using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using SideDesk.Models;

namespace SideDesk.Controls
{
    /// <summary>
    /// 数据块落卡逻辑（<see cref="NativeModePanel"/> 的分片）：
    /// **数据看板是容器** —— 条目进已有看板的 DashboardItems，没有才新建一张。
    /// 独立成片的理由与 AddCards 分片相同：巨类基线只减不增，会长大的逻辑不进基线文件。
    /// </summary>
    public partial class NativeModePanel
    {
        /// <summary>在窗口里找已有的数据看板（递归含分组子面板）。语义与 App.DashboardWs 的
        /// FindDashboardPanel 一致 —— 那里落"首个微屏"，这里落"当前窗口"。</summary>
        private static PanelItem? FindDashboardPanelIn(Models.WindowConfig window)
        {
            Models.PanelItem? Visit(PanelItem p)
            {
                if (p.Type == PanelType.DataDashboard) return p;
                if (p.ChildPanels != null)
                    foreach (var c in p.ChildPanels)
                    {
                        var r = Visit(c);
                        if (r != null) return r;
                    }
                return null;
            }
            foreach (var p in window.Panels)
            {
                var r = Visit(p);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>
        /// 把一条数据项落进当前窗口**已有的**数据看板；没有才新建一张。
        /// <b>数据看板是容器</b>：条目进它的 DashboardItems，而不是一条数据一张卡 ——
        /// 否则扩展/市场每推一条就多一张卡，微屏很快被同名卡刷满（2026-09-29 用户实测截图）。
        /// </summary>
        private void AddDashboardItemToCurrentWindow(DataDashboardItem item)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var dash = FindDashboardPanelIn(_currentWindowConfig);
            if (dash != null)
            {
                dash.DashboardItems ??= new List<DataDashboardItem>();
                dash.DashboardItems.Add(item);
                _configManager.Save();
                Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
                RenderPanels();
                return;
            }
            AddTopLevelPanel(new PanelItem
            {
                Type = PanelType.DataDashboard,
                Title = Framework.Lang.T("common.dataDashboard"),
                DashboardItems = new List<DataDashboardItem> { item }
            });
        }

        /// <summary>把一条数据项落进**分组内已有的**数据看板（只看直属子面板 —— 分组是用户
        /// 显式的容器语义，找不到不逃逸到顶层）；没有才在分组里新建一张。</summary>
        private void AddDashboardItemToGroup(PanelItem groupItem, DataDashboardItem item, int insertIndex = -1)
        {
            var dash = groupItem.ChildPanels?.FirstOrDefault(c => c.Type == PanelType.DataDashboard);
            if (dash != null)
            {
                dash.DashboardItems ??= new List<DataDashboardItem>();
                dash.DashboardItems.Add(item);
            }
            else
            {
                InsertChildPanel(groupItem, new PanelItem
                {
                    Type = PanelType.DataDashboard,
                    DashboardItems = new List<DataDashboardItem> { item }
                }, insertIndex);
            }
            _configManager?.Save();
            if (_configManager != null) Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
            RenderPanels();
        }

    }
}
