using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 插件市场页：状态与安装/卸载流程在 <see cref="PluginMarketViewModel"/>，
/// 本文件只做「需要窗口」的接线——确认框/提示框的 owner、宿主插件列表刷新。
/// </summary>
public partial class PluginMarketPage : UserControl
{
    private readonly PluginMarketViewModel _viewModel;

    public PluginMarketPage() : this(new PluginMarketViewModel())
    {
    }

    /// <summary>注入 ViewModel（单测/预览用；默认构造走真实接缝）</summary>
    public PluginMarketPage(PluginMarketViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.RefreshHostPluginList = RefreshHostPanels;

        Loaded += async (s, e) => await _viewModel.RefreshAsync();
    }

    /// <summary>供宿主窗口调用</summary>
    public PluginMarketViewModel ViewModel => _viewModel;

    /// <summary>安装/卸载后即时重渲染所有主窗口的原生面板（与 PluginsSettingsPage 同口径）</summary>
    private static void RefreshHostPanels()
    {
        foreach (Window window in Application.Current.Windows)
            if (window is MainWindow mw) mw.RefreshNativePanels();
    }
}
