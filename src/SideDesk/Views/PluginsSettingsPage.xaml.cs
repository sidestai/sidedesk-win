using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SideDesk.Framework;
using SideDesk.ViewModels;
using SideDesk.Windows;

namespace SideDesk.Views;

/// <summary>
/// 设置-插件页（[UI-2] #72 Stage 4d 第二批）：页面状态与流程在
/// <see cref="PluginSettingsViewModel"/>，本文件只做「需要窗口/宿主」的接线——
/// 确认框与提示框的 owner、选本地插件包、插件市场/模块授权/插件设置三个窗口，
/// 以及启停插件后重渲染所有主窗口的原生面板。
/// </summary>
public partial class PluginsSettingsPage : UserControl
{
    private readonly PluginSettingsViewModel _viewModel;

    public PluginsSettingsPage()
    {
        InitializeComponent();
        _viewModel = new PluginSettingsViewModel();
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.ConfirmDelete = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.PickZipFile = () =>
        {
            var dlg = new OpenFileDialog
            {
                Filter = Lang.T("settings.pluginZipFilter"),
                Title = Lang.T("settings.selectPluginPackage"),
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        };
        _viewModel.OpenMarket = () => MarketWindow.Open("/plugin-market", Lang.T("market.pluginMarketEmoji"));
        _viewModel.OpenModuleAuth = () =>
        {
            new ModuleAuthorizationWindow { Owner = owner() }.ShowDialog();
            RuntimeLog.Debug("Modules", "[auth] 模块授权窗口已关闭");
        };
        _viewModel.OpenPluginSettings = config => new PluginSettingsWindow(config) { Owner = owner() }.Show();
        _viewModel.RefreshHostPanels = RefreshHostPanels;
    }

    /// <summary>供宿主设置窗口调用（导航到本页时触发刷新）</summary>
    public PluginSettingsViewModel ViewModel => _viewModel;

    /// <summary>插件启停/删除后即时重渲染所有主窗口的原生面板（禁用即显示「插件未加载」，启用即加载 UI）</summary>
    private static void RefreshHostPanels()
    {
        foreach (Window window in Application.Current.Windows)
            if (window is MainWindow mw) mw.RefreshNativePanels();
    }
}
