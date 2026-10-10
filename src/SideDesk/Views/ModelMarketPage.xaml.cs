using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 模型市场页：状态与筛选/排序/应用流程在 <see cref="ModelMarketViewModel"/>，
/// 本文件只做「需要窗口」的接线——提示框的 owner。
/// </summary>
public partial class ModelMarketPage : UserControl
{
    private readonly ModelMarketViewModel _viewModel;

    public ModelMarketPage() : this(new ModelMarketViewModel())
    {
    }

    /// <summary>注入 ViewModel（单测/预览用；默认构造走真实接缝）</summary>
    public ModelMarketPage(ModelMarketViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);

        Loaded += async (s, e) => await _viewModel.RefreshAsync();
    }

    /// <summary>供宿主窗口调用</summary>
    public ModelMarketViewModel ViewModel => _viewModel;
}
