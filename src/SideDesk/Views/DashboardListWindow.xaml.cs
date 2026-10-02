using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 我的数据看板窗口（[UI-2] #72 Stage 4d 第十六批）：列表与命令在
/// <see cref="MyDataDashboardViewModel"/>，本文件只做接线——
/// 装载 VM 并把「添加后台数据项」窗口注入为 <c>AddItem</c>。
/// </summary>
public partial class DashboardListWindow : ThemedWindow
{
    private readonly MyDataDashboardViewModel _viewModel;

    public DashboardListWindow(MyDataDashboardViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.AddItem = () => new AddBackgroundDashItemWindow { Owner = this }.ShowDialog() == true;
    }
}
