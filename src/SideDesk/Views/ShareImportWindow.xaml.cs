using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 导入分享对话框（[UI-2] #72 Stage 4c）：输入短码/链接 → 预览 → 确认导入。
/// <para>
/// 整改前这段界面是 MainWindow 里约 270 行命令式构建（已删除）；现在界面在本 XAML、
/// 状态与命令在 <see cref="ShareImportViewModel"/>，本类只留三件窗口级的事：
/// 装配 DataContext、标题栏拖动、把查询失败消息框的 owner 指到自己。
/// </para>
/// </summary>
public partial class ShareImportWindow : ThemedWindow
{
    /// <summary>导入要动 MainWindow 的配置与 dock 状态，故 ViewModel 由调用方装配后注入</summary>
    public ShareImportWindow(ShareImportViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        // 消息框须弹在本对话框之上，而 ViewModel 构造早于窗口，只能在此后置注入
        viewModel.ShowMessage ??= (title, text) => ThemedMessageBox.Show(this, text, title);
    }

    /// <summary>标题栏拖动（按在按钮上时不拖动，与原实现一致）</summary>
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button) return;
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
