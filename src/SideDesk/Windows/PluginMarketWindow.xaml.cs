using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.ViewModels;
using SideDesk.Views;

namespace SideDesk.Windows;

/// <summary>市场页签</summary>
public enum MarketTab
{
    /// <summary>插件市场</summary>
    Plugins,
    /// <summary>模型市场</summary>
    Models,
    /// <summary>Agent 工具市场</summary>
    AgentTools
}

/// <summary>
/// 市场窗口：插件 / 模型 / Agent 工具三 Tab 壳（原生 WPF 市场页，替代旧 WebView2 SPA 入口；
/// MarketWindow + PluginMarketBridge 协议桥保留给 app-market 等）。
/// 各页（PluginMarketPage / ModelMarketPage / AgentToolMarketPage）自带动词流程与 ViewModel，本壳只负责页签切换。
/// </summary>
public partial class PluginMarketWindow : ThemedWindow
{
    private readonly PluginMarketViewModel? _pluginViewModel;
    private PluginMarketPage? _pluginsPage;
    private ModelMarketPage? _modelsPage;
    private AgentToolMarketPage? _agentToolsPage;

    /// <summary>创建市场窗口（页面自带 ViewModel 与接线）</summary>
    public PluginMarketWindow(MarketTab initialTab = MarketTab.Plugins)
    {
        InitializeComponent();
        SelectTab(initialTab);
    }

    /// <summary>注入插件市场 ViewModel（单测/预览用；默认构造走真实接缝）</summary>
    public PluginMarketWindow(PluginMarketViewModel viewModel, MarketTab initialTab = MarketTab.Plugins)
    {
        InitializeComponent();
        _pluginViewModel = viewModel;
        SelectTab(initialTab);
    }

    /// <summary>打开市场窗口（静态便捷方法，与 MarketWindow.Open 同形）</summary>
    public static void Open(Window? owner, MarketTab initialTab = MarketTab.Plugins)
    {
        var win = new PluginMarketWindow(initialTab) { Owner = owner };
        win.Show();
    }

    /// <summary>勾选初始页签（触发 Checked → 切页；激活态反色由 MarketTabButton 样式承担）</summary>
    private void SelectTab(MarketTab tab)
    {
        tabPlugins.IsChecked = tab == MarketTab.Plugins;
        tabModels.IsChecked = tab == MarketTab.Models;
        tabAgentTools.IsChecked = tab == MarketTab.AgentTools;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        // XAML 解析期 hostContainer 尚未就绪，此时忽略（初始勾选由构造函数事后补发）
        if (hostContainer is null) return;
        SwitchTab(sender switch
        {
            _ when ReferenceEquals(sender, tabModels) => MarketTab.Models,
            _ when ReferenceEquals(sender, tabAgentTools) => MarketTab.AgentTools,
            _ => MarketTab.Plugins,
        });
    }

    private void SwitchTab(MarketTab tab)
    {
        hostContainer.Content = tab switch
        {
            MarketTab.Models => _modelsPage ??= new ModelMarketPage(),
            MarketTab.AgentTools => _agentToolsPage ??= new AgentToolMarketPage(),
            _ => _pluginsPage ??= _pluginViewModel != null
                ? new PluginMarketPage(_pluginViewModel)
                : new PluginMarketPage(),
        };
    }
}
