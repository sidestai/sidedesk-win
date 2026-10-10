using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-开发者页（[UI-2] #72 Stage 4d）：API 密钥管理 + AI 环境体检入口 + 隐藏的通知测试面板。
/// <para>
/// 整改前这一页由 <c>SettingsWindow.xaml</c> 的 StackPanel 加
/// <c>SettingsWindow.ApiKey.cs</c> / <c>SettingsWindow.EnvScan.cs</c> 两个 partial 命令式实现，
/// 现在界面是 <c>DeveloperSettingsPage.xaml</c>，状态与命令在
/// <see cref="DeveloperSettingsViewModel"/>，code-behind 只剩两件与「宿主窗口」耦合的事：
/// </para>
/// <list type="number">
/// <item>把需要 owner 窗口的四件事注入 ViewModel（消息框、删除确认、新建密钥对话框、体检窗口）——
/// owner 必须是设置窗口本身，故不能在 ViewModel 里 new；</item>
/// <item>把可见性变化同步给 ViewModel（F12 计数只在开发者页可见时生效）。</item>
/// </list>
/// </summary>
public partial class DeveloperSettingsPage : UserControl
{
    private readonly DeveloperSettingsViewModel _viewModel;

    public DeveloperSettingsPage()
    {
        InitializeComponent();
        _viewModel = new DeveloperSettingsViewModel();
        DataContext = _viewModel;

        // 注入时窗口尚未成形，故用取值函数延迟到真正调用；ShowDialog/Show 允许 owner 为 null
        Func<Window?> owner = () => Window.GetWindow(this);

        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.ConfirmDelete = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.ConfirmClearMemory = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);   // #430 清空记忆二次确认
        _viewModel.PickKeyDraft = async () =>
        {
            var teams = await Composition.AppContainer.Resolve<TeamService>().ListTeamsAsync() ?? new List<Team>();
            var dialog = new ApiKeyCreateDialog(teams) { Owner = owner() };
            if (dialog.ShowDialog() != true) return null;
            return new ApiKeyDraft(dialog.KeyName, dialog.CorpId);
        };
        _viewModel.OpenEnvScan = () => new EnvScanWindow { Owner = owner() }.Show();

        IsVisibleChanged += (_, _) => _viewModel.IsPageVisible = IsVisible;
    }

    /// <summary>页面 ViewModel（宿主设置窗口导航到本页时调 <c>OnPageShown</c>、按键时调 <c>OnF12Pressed</c>）</summary>
    public DeveloperSettingsViewModel ViewModel => _viewModel;
}
