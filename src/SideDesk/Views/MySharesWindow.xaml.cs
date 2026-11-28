using System.Windows;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 「我的分享」窗口（[UI-2] #72 Stage 4d 第十五批）：列表与取消分享在
/// <see cref="MySharesViewModel"/>，本文件只做接线——注入确认与提示框、把取消分享的点击转交 VM。
/// </summary>
public partial class MySharesWindow : ThemedWindow
{
    private readonly MySharesViewModel _viewModel;

    public MySharesWindow(MySharesViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(this, message, title);
        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(this, message, title);
    }

    /// <summary>取消分享（确认与结果提示都在 VM 里）</summary>
    private async void CancelShare_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ShareRowViewModel row)
            await _viewModel.CancelAsync(row);
    }
}
