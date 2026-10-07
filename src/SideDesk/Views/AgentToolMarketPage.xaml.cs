using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// Agent 工具市场页：状态与安装/官网引导流程在 <see cref="AgentToolMarketViewModel"/>，
/// 本文件只做「需要窗口」的接线——确认框/提示框的 owner。
/// </summary>
public partial class AgentToolMarketPage : UserControl
{
    private readonly AgentToolMarketViewModel _viewModel;

    public AgentToolMarketPage() : this(new AgentToolMarketViewModel())
    {
    }

    /// <summary>注入 ViewModel（单测/预览用；默认构造走真实接缝）</summary>
    public AgentToolMarketPage(AgentToolMarketViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);

        Loaded += async (s, e) => await _viewModel.RefreshAsync();
    }

    /// <summary>供宿主窗口调用</summary>
    public AgentToolMarketViewModel ViewModel => _viewModel;
}
