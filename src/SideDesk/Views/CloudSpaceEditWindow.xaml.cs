using System.Windows;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// WebDAV 云盘编辑器窗口（[UI-2] #72 Stage 4d 第七批）：字段与保存流程在
/// <see cref="CloudSpaceEditViewModel"/>，本文件只做窗口接线（提示框 owner、密码框同步、按钮关闭）。
/// </summary>
public partial class CloudSpaceEditWindow : ThemedWindow
{
    private readonly CloudSpaceEditViewModel _viewModel;

    public CloudSpaceEditWindow(CloudSpaceEditViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(this, message, title);

        // PasswordBox.Password 不是依赖属性：手工双向同步
        PasswordInput.Password = _viewModel.Password;
        PasswordInput.PasswordChanged += (_, _) => _viewModel.Password = PasswordInput.Password;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 校验失败时 Save 返回 false（VM 已提示），窗口保持打开让用户改
        if (!_viewModel.Save()) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
