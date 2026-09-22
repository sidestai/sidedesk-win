using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using System.Windows.Threading;

namespace SideDesk.Controls;

/// <summary>
/// NativeModePanel 的卡片拖拽分片（#93：手机式长按抓取，从主文件拆出并重写）。
/// 交互对齐手机：**按住卡片标题栏 ≥450ms 即抓起**（卡片半透明反馈），随后移动即拖、松手落位——
/// 排序不再要求先进"编辑模式"（原交互入口深、用户报"拖拽不好用"的根源）。
/// 短按不受影响：450ms 内松手 = 普通点击（标题栏按钮照常）；450ms 内移动超阈值 = 判为划动，取消抓取资格。
/// 编辑模式保留原职责（删除按钮/调高手柄的显隐），只是不再作为拖拽的门。
/// </summary>
public partial class NativeModePanel
{
    /// <summary>长按抓取判定时长</summary>
    private static readonly TimeSpan PanelDragPressDelay = TimeSpan.FromMilliseconds(450);

    private DispatcherTimer? _panelDragTimer;
    private Point _panelDragPressPos;
    private FrameworkElement? _panelDragSource;
    private PanelItem? _panelDragItem;

    /// <summary>标题栏拖拽手柄标记：仅带此 Tag 的元素（含其子元素）具备长按抓取资格（自主文件迁入）</summary>
    private const string PanelDragHandleTag = "panelDragHandle";

    /// <summary>挂载长按拖拽（每张卡片一次；抓取资格仍限标题栏——内容区留给点击/滚动/选择）</summary>
    private void AttachPanelDragHandlers(FrameworkElement fe, PanelItem item)
    {
        fe.PreviewMouseLeftButtonDown += (s, e) =>
        {
            // 调高进行中不抢（拖高与调序共用标题栏区域）
            if (!IsWithinPanelDragHandle(e.OriginalSource, fe) || _resizingModule)
            {
                CancelPanelDragPress();
                return;
            }
            _panelDragPressPos = e.GetPosition(fe);
            _panelDragSource = fe;
            _panelDragItem = item;
            if (_panelDragTimer == null)
            {
                _panelDragTimer = new DispatcherTimer { Interval = PanelDragPressDelay };
                _panelDragTimer.Tick += PanelDragPressTimer_Tick;
            }
            _panelDragTimer.Start();
        };
        fe.PreviewMouseMove += (s, e) =>
        {
            if (_panelDragSource != fe || e.LeftButton != MouseButtonState.Pressed) return;
            // 到点前的移动判为划动（滚动/挪手），取消本次抓取——手机同款语义
            var pos = e.GetPosition(fe);
            if (Math.Abs(pos.X - _panelDragPressPos.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(pos.Y - _panelDragPressPos.Y) > SystemParameters.MinimumVerticalDragDistance)
                CancelPanelDragPress();
        };
        fe.PreviewMouseLeftButtonUp += (s, e) => { if (_panelDragSource == fe) CancelPanelDragPress(); };
    }

    /// <summary>长按到点：左键仍按着即抓起并进入拖拽（DoDragDrop 阻塞至松手）</summary>
    private void PanelDragPressTimer_Tick(object? sender, EventArgs e)
    {
        var fe = _panelDragSource;
        var item = _panelDragItem;
        CancelPanelDragPress();
        if (fe == null || item == null) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed) return; // 恰好松手：当作点击放行

        // 抓起反馈：卡片半透明，松手在 finally 恢复
        fe.Opacity = 0.65;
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
    }

    private void CancelPanelDragPress()
    {
        _panelDragTimer?.Stop();
        _panelDragSource = null;
        _panelDragItem = null;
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
