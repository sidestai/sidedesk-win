using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-大模型页（[UI-2] #72 Stage 4d 第三批）：页面状态与流程在
/// <see cref="LlmKeysSettingsViewModel"/>，本文件只做「需要窗口/进程」的接线——
/// 确认框与提示框的 owner、官方 Key 申请地址用系统浏览器打开、打开表单后 Key 输入框取焦点。
/// </summary>
public partial class LlmKeysSettingsPage : UserControl
{
    private readonly LlmKeysSettingsViewModel _viewModel;

    public LlmKeysSettingsPage()
    {
        InitializeComponent();
        _viewModel = new LlmKeysSettingsViewModel();
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.OpenUrl = url =>
        {
            // 系统浏览器打开；失败静默，不打断保存流程（与整改前一致）
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        };
        _viewModel.FocusApiKey = () => ApiKeyBox.Focus();
    }

    /// <summary>供宿主设置窗口调用（导航到本页时触发刷新）</summary>
    public LlmKeysSettingsViewModel ViewModel => _viewModel;
}
