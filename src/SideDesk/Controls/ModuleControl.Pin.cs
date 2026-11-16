using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SideDesk.Controls;

/// <summary>
/// 卡片标题栏的两件小事：编辑态的双击重命名、置顶标记。
/// 从 ModuleControl.cs 拆出——该文件是冻结巨类，只能减不能加。
/// </summary>
public partial class ModuleControl
{
    /// <summary>编辑模式：标题可双击重命名（引用分享只读时改为提示）。</summary>
    private void AttachTitleEditBehavior()
    {
        if (!IsEditMode) return;
        _titleBlock.Cursor = Cursors.Hand;
        _titleBlock.ToolTip = Framework.Lang.T("nativePanel.doubleClickToRename");
        _titleBlock.MouseLeftButtonDown += (s, e) =>
        {
            if (e.ClickCount == 2)
            {
                // 引用分享只读：禁止重命名
                if (EditBlocked) { ShowReadOnlyHint(_titleBlock); e.Handled = true; return; }
                OnRenamePanel?.Invoke(Item, DefaultTitle);
                e.Handled = true;
            }
        };
    }

    /// <summary>置顶卡片在标题左侧挂一条竖向色条；未置顶不占位。</summary>
    private void TryAppendPinMark()
    {
        if (!Item.IsPinned) return;
        var bar = new Border
        {
            Width = 3,
            Margin = new Thickness(0, 1, 4, 1),
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        bar.SetResourceReference(BackgroundProperty, "BrushPinMark");
        DockPanel.SetDock(bar, Dock.Left);
        _header.Children.Insert(0, bar);
    }
}
