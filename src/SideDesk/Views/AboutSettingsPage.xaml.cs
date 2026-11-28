using SideDesk.Framework;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;
using SideDesk.Windows;

namespace SideDesk.Views;

/// <summary>
/// 设置-关于页（[UI-2] #72 Stage 4d 第四批）：状态与更新流程在
/// <see cref="AboutSettingsViewModel"/>，本文件只做「需要窗口/线程」的接线——
/// 二维码对话框与提示框的 owner、外链走系统浏览器、更新事件回主线程（Dispatcher）。
/// </summary>
public partial class AboutSettingsPage : UserControl
{
    private readonly AboutSettingsViewModel _viewModel;

    public AboutSettingsPage()
    {
        InitializeComponent();
        _viewModel = new AboutSettingsViewModel(uiInvoke: action => UiDispatch.Send(action));
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.ShowQrDialog = () => new WechatQrDialog { Owner = owner() }.ShowDialog();
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.OpenUrl = url =>
        {
            // 系统浏览器打开；失败静默，不打断界面（与整改前一致）
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };
    }

    /// <summary>供宿主设置窗口调用（导航到本页时刷新语言相关的支持链接显隐）</summary>
    public AboutSettingsViewModel ViewModel => _viewModel;
}
