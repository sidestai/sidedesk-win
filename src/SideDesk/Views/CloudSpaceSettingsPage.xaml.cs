using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;
using SideDesk.Windows;

namespace SideDesk.Views;

/// <summary>
/// 设置-云空间页（[UI-2] #72 Stage 4d 第七批）：列表与命令在
/// <see cref="CloudSpaceSettingsViewModel"/>，本文件只做「需要窗口/进程」的接线——
/// 删除确认与提示框 owner、外部链接、四类打开窗口，以及两个编辑器窗口的弹出与结果处理。
/// </summary>
public partial class CloudSpaceSettingsPage : UserControl
{
    private readonly CloudSpaceSettingsViewModel _viewModel;

    public CloudSpaceSettingsPage()
    {
        InitializeComponent();
        _viewModel = new CloudSpaceSettingsViewModel();
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.OpenExternalUrl = url =>
        {
            // 系统浏览器打开；失败静默（与整改前一致）
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };
        _viewModel.OpenBaiduPan = () => new BaiduPanWindow().Show();
        _viewModel.OpenCloudDrive = () => new CloudDriveWindow().Show();
        _viewModel.OpenCloudDriveForS3 = source => new CloudDriveWindow(source).Show();
        _viewModel.OpenCloudDriveForWebDav = source => new CloudDriveWindow(source).Show();
        _viewModel.OpenWebDavEditor = space =>
        {
            var editor = new CloudSpaceEditViewModel(new CloudSpaceStore(), space, () => _viewModel.CurrentCorp());
            var window = new CloudSpaceEditWindow(editor) { Owner = owner() };
            if (window.ShowDialog() == true) _viewModel.ReloadSpaces();
        };
        _viewModel.OpenS3Editor = source =>
        {
            var editor = new S3SourceEditViewModel(new CloudSpaceStore(), source, () => _viewModel.CurrentCorp());
            var window = new S3SourceEditWindow(editor) { Owner = owner() };
            if (window.ShowDialog() == true) _viewModel.ReloadSpaces();
        };
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读列表）</summary>
    public CloudSpaceSettingsViewModel ViewModel => _viewModel;

    /// <summary>点「添加云空间」在按钮下弹出「Amazon S3 / WebDAV」两项菜单</summary>
    private void AddSpace_Click(object sender, RoutedEventArgs e)
    {
        if (AddSpaceButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = AddSpaceButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
