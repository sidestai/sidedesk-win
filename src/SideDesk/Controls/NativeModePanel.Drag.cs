using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// NativeModePanel 的卡片拖拽分片（#93：手机式长按抓取）。
/// 交互对齐手机：**按住卡片标题栏 ≥450ms 即抓起**（卡片半透明反馈），移动即拖、松手落位——
/// 排序不再要求先进"编辑模式"。短按不受影响（标题栏按钮照常）；等待期移动 = 划动取消。
/// 计时状态机在共享基元 <see cref="LongPressDrag"/>（与快捷组子图标拖拽同源）。
/// </summary>
public partial class NativeModePanel
{
    /// <summary>标题栏拖拽手柄标记：仅带此 Tag 的元素（含其子元素）具备长按抓取资格（自主文件迁入）</summary>
    private const string PanelDragHandleTag = "panelDragHandle";

    /// <summary>挂载长按拖拽（每张卡片一次；抓取资格限标题栏——内容区留给点击/滚动/选择）</summary>
    private void AttachPanelDragHandlers(FrameworkElement fe, PanelItem item)
    {
        LongPressDrag.Attach(fe,
            canGrab: src => !_resizingModule && IsWithinPanelDragHandle(src, fe), // 调高进行中不抢
            drag: () =>
            {
                fe.Opacity = 0.65; // 抓起反馈
                try
                {
                    var data = new DataObject("PanelItemId", item.Id);
                    // 置顶区为空时临时展开为拖放目标（保留拖拽置顶能力），拖拽结束后还原
                    BeginPinnedDropTarget();
                    DragDrop.DoDragDrop(fe, data, DragDropEffects.Move);
                }
                finally
                {
                    fe.Opacity = 1;
                    HidePanelDragIndicator();
                    HidePinnedDragIndicator();
                    SyncPinnedAreaVisibility(AnyPinnedPanels());
                }
            });
    }

    /// <summary>判断鼠标事件源是否位于某个「标题栏拖拽手柄」内（向上遍历至 stopAt 为止；自主文件迁入）</summary>
    private bool IsWithinPanelDragHandle(object? source, FrameworkElement stopAt)
    {
        DependencyObject? d = source as DependencyObject;
        while (d != null)
        {
            if (d is FrameworkElement f && (f.Tag as string) == PanelDragHandleTag) return true;
            if (ReferenceEquals(d, stopAt)) return false;
            d = (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
}
