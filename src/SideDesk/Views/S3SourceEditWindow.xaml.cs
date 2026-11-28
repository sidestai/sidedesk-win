using System.Diagnostics;
using System.Windows;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// Amazon S3 存储源编辑器窗口（[UI-2] #72 Stage 4d 第七批）：字段与保存 / 测试连接 /
/// 获取密钥流程在 <see cref="S3SourceEditViewModel"/>，本文件只做窗口接线
/// （提示框 owner、两个密码框同步、打开外部链接、按钮关闭）。
/// </summary>
public partial class S3SourceEditWindow : ThemedWindow
{
    private readonly S3SourceEditViewModel _viewModel;

    public S3SourceEditWindow(S3SourceEditViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(this, message, title);
        _viewModel.OpenExternalUrl = url =>
        {
            // 系统浏览器打开；失败静默（与整改前一致）
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };

        // PasswordBox.Password 不是依赖属性：两个密码框都手工双向同步
        SecretKeyInput.Password = _viewModel.SecretKey;
        SecretKeyInput.PasswordChanged += (_, _) => _viewModel.SecretKey = SecretKeyInput.Password;
        SessionTokenInput.Password = _viewModel.SessionToken;
        SessionTokenInput.PasswordChanged += (_, _) => _viewModel.SessionToken = SessionTokenInput.Password;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 校验失败时 Save 返回 false（VM 已提示），窗口保持打开让用户改
        if (!_viewModel.Save()) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
