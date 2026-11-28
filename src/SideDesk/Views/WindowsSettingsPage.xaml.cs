using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-微屏窗口页（[UI-2] #72 Stage 4d 第十五批）：状态与流程在
/// <see cref="WindowsSettingsViewModel"/>，本文件只做接线——
/// 四个注入（提示 / 确认 / 导入短码输入 / 结构编辑器 / 我的分享 / 分享对话框）与 ⋯ 行菜单的弹出。
/// </summary>
public partial class WindowsSettingsPage : UserControl
{
    private readonly WindowsSettingsViewModel _viewModel;

    public WindowsSettingsPage()
    {
        InitializeComponent();
        _viewModel = new WindowsSettingsViewModel();
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);

        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.RequestShareCode = () =>
        {
            // 复用团队批做的单行输入弹窗（原实现是命令式搭的 340×200 小窗）
            var dlg = new TextInputWindow(Lang.T("common.importWindow"), "") { Owner = owner() };
            return dlg.ShowDialog() == true ? dlg.Value : null;
        };
        _viewModel.OpenStructureEditor = localId =>
            new WindowStructureEditorWindow(_viewModel.CreateStructureEditor(localId)) { Owner = owner() }.Show();
        _viewModel.OpenMyShares = () =>
            new MySharesWindow(_viewModel.CreateMyShares()) { Owner = owner() }.Show();
        _viewModel.ShowCreateShare = (barServerId, itemServerId, title) =>
            ThemedMessageBox.ShowCreateShareDialog(owner(), barServerId, itemServerId, title);
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读窗口列表）</summary>
    public WindowsSettingsViewModel ViewModel => _viewModel;

    /// <summary>⋯ 按钮：弹出该行的操作菜单（编辑 / 分享 / 删除）</summary>
    private void RowMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not WindowRowViewModel row) return;

        var menu = new ContextMenu();
        menu.SetResourceReference(FrameworkElement.StyleProperty, "DarkContextMenuStyle");

        var editItem = new MenuItem { Header = Lang.T("common.edit"), IsEnabled = row.IsLocal && row.CanEdit };
        editItem.Click += (_, _) => _viewModel.EditWindow(row);
        menu.Items.Add(editItem);

        if (row.CanShare)
        {
            var shareItem = new MenuItem { Header = Lang.T("common.share") };
            shareItem.Click += (_, _) => _viewModel.ShareWindow(row);
            menu.Items.Add(shareItem);
        }

        var deleteItem = new MenuItem
        {
            Header = Lang.T("common.delete"),
            Foreground = Brushes.IndianRed,
            IsEnabled = row.IsLocal && row.CanDelete,
        };
        deleteItem.Click += async (_, _) => await _viewModel.DeleteWindowAsync(row);
        menu.Items.Add(deleteItem);

        menu.PlacementTarget = fe;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
