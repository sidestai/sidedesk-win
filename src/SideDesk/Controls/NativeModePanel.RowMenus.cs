using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;

namespace SideDesk.Controls
{
    /// <summary>
    /// 行级右键菜单的构建件（<see cref="NativeModePanel"/> 的分片，#470）。
    /// 「卡片视觉快捷」（隐藏外框/置顶）的唯一实现 + 打卡行菜单整段迁此——
    /// 主分片与 CheckIn 分片都在巨类冻结名单，统一形状带来的新增不该占它们的预算。
    /// 行级菜单统一形状：条目业务项 + ― + 卡片视觉快捷（业务项不限，快捷段固定）。
    /// </summary>
    public partial class NativeModePanel
    {
        /// <summary>构建「置顶显示」可勾选菜单项：勾选后卡片固定渲染在滚动区上方的置顶区，压缩滚动区高度</summary>
        private MenuItem BuildPinMenuItem(PanelItem item)
        {
            var mi = new MenuItem
            {
                Header = Framework.Lang.T("nativePanel.pinOnTop"),
                IsCheckable = true,
                IsChecked = item.IsPinned
            };
            mi.Click += (s, e) =>
            {
                item.IsPinned = mi.IsChecked;
                _configManager?.Save();
                RenderPanels();
            };
            return mi;
        }

        /// <summary>构建「隐藏卡片外框」可勾选菜单项（行级菜单的卡片视觉快捷，#470 统一形状）</summary>
        private MenuItem BuildHideFrameMenuItem(PanelItem item)
        {
            var mi = new MenuItem
            {
                Header = Framework.Lang.T("common.hideModuleFrame"),
                IsCheckable = true,
                IsChecked = item.HideFrame
            };
            mi.Click += (s, e) =>
            {
                item.HideFrame = mi.IsChecked;
                _configManager?.Save();
                RenderPanels();
            };
            return mi;
        }

        /// <summary>打卡行右键菜单：编辑/删除 + ― + 卡片视觉快捷（#470 统一形状）</summary>
        private ContextMenu BuildCheckInRowMenu(PanelItem panel, CheckInItem ci)
        {
            var menu = new ContextMenu();
            var editMi = new MenuItem { Header = Framework.Lang.T("common.edit") };
            editMi.Click += (_, _) => ShowCheckInEditor(panel, ci);
            menu.Items.Add(editMi);
            var delMi = new MenuItem { Header = Framework.Lang.T("common.delete") };
            delMi.Click += (_, _) =>
            {
                panel.CheckInItems?.Remove(ci);
                CheckInCardSupport.ReindexCheckIn(panel);
                CardCtx.ConfigManager?.Save();
                RefreshSinglePanel(panel);
            };
            menu.Items.Add(delMi);
            menu.Items.Add(new Separator());
            menu.Items.Add(BuildHideFrameMenuItem(panel));
            menu.Items.Add(BuildPinMenuItem(panel));
            return menu;
        }
    }
}
