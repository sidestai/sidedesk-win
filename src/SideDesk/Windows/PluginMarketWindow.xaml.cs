using System.Windows;
using SideDesk.Controls;
using SideDesk.ViewModels;
using SideDesk.Views;

namespace SideDesk.Windows;

/// <summary>
/// 插件市场窗口：原生 WPF 市场页（浏览/搜索/安装/更新/卸载），
/// 替代旧 WebView2 SPA 入口（MarketWindow + PluginMarketBridge 协议桥保留给 app-market 等）。
/// </summary>
public partial class PluginMarketWindow : ThemedWindow
{
    /// <summary>创建市场窗口（页面自带 ViewModel 与接线）</summary>
    public PluginMarketWindow() : this(new PluginMarketViewModel())
    {
    }

    /// <summary>注入 ViewModel（单测/预览用；默认构造走真实接缝）</summary>
    public PluginMarketWindow(PluginMarketViewModel viewModel)
    {
        InitializeComponent();
        hostContainer.Content = new PluginMarketPage(viewModel);
    }

    /// <summary>打开市场窗口（静态便捷方法，与 MarketWindow.Open 同形）</summary>
    public static void Open(Window? owner)
    {
        var win = new PluginMarketWindow { Owner = owner };
        win.Show();
    }
}
