using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 窗口结构编辑器窗口（[UI-2] #72 Stage 4d 第十五批）：树与拖放逻辑在
/// <see cref="WindowStructureEditorViewModel"/>，本文件只做接线——
/// 拖放的命中测试与阈值判定（纯视觉树操作）、节点右键菜单两项动作的转交、
/// 确认框与分享对话框的注入，以及保存 / 取消时关窗。
/// </summary>
public partial class WindowStructureEditorWindow : ThemedWindow
{
    private readonly WindowStructureEditorViewModel _viewModel;

    /// <summary>当前正在拖拽的节点</summary>
    private WindowTreeNodeViewModel? _draggedNode;

    /// <summary>鼠标按下位置（用于判定拖拽阈值）</summary>
    private Point _dragStart;

    public WindowStructureEditorWindow(WindowStructureEditorViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(this, message, title);
        _viewModel.ShowCreateShare = (barServerId, itemServerId, title) =>
            ThemedMessageBox.ShowCreateShareDialog(this, barServerId, itemServerId, title);
        _viewModel.Saved += Close;
        _viewModel.Cancelled += Close;
    }

    // ==================== 拖放 ====================

    private void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _draggedNode = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as WindowTreeNodeViewModel;
    }

    private void Tree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedNode == null) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var dragged = _draggedNode;
        _draggedNode = null;
        DragDrop.DoDragDrop(StructureTree, new DataObject(typeof(PanelItemMarker), dragged), DragDropEffects.Move);
    }

    private void Tree_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => _draggedNode = null;

    private void Tree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(PanelItemMarker)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Tree_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(typeof(PanelItemMarker)) is not PanelItemMarker marker) return;

        var targetItem = FindTreeViewItemAt(StructureTree, e.GetPosition(StructureTree));
        var target = targetItem?.DataContext as WindowTreeNodeViewModel;

        double fraction = 0.5;
        if (targetItem != null)
        {
            double y = e.GetPosition(targetItem).Y;
            fraction = y / Math.Max(1, targetItem.ActualHeight);
        }

        if (_viewModel.MoveNode(marker.Node, target, targetItem == null ? 1.0 : fraction))
            _viewModel.RebuildTree();
    }

    // ==================== 节点右键菜单 ====================

    private void DeleteNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is WindowTreeNodeViewModel node)
            _viewModel.RemoveNode(node);
    }

    private void ShareNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is WindowTreeNodeViewModel node)
            _viewModel.ShareNode(node);
    }

    // ==================== 拖放用的数据对象与视觉树辅助 ====================

    /// <summary>拖放载荷：包一层类型标记，避免与其他拖放（如文件）冲突</summary>
    private sealed record PanelItemMarker(WindowTreeNodeViewModel Node);

    /// <summary>沿可视树向上查找指定类型的祖先（兼容 ContentElement：非 Visual 时改走逻辑树）</summary>
    private static T? FindAncestor<T>(DependencyObject? dep) where T : DependencyObject
    {
        while (dep != null && dep is not T)
        {
            dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(dep)
                : LogicalTreeHelper.GetParent(dep);
        }
        return dep as T;
    }

    /// <summary>命中测试：获取指定坐标处的 TreeViewItem</summary>
    private static TreeViewItem? FindTreeViewItemAt(TreeView tree, Point point)
    {
        var hit = VisualTreeHelper.HitTest(tree, point);
        var dep = hit?.VisualHit;
        while (dep != null && dep is not TreeViewItem)
            dep = VisualTreeHelper.GetParent(dep);
        return dep as TreeViewItem;
    }
}
