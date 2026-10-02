using System.Windows;
using System.Windows.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-通用页（[UI-2] #72 Stage 4d 第十三批）：状态与流程在
/// <see cref="GeneralSettingsViewModel"/>，本文件只做接线——
/// 提示框、「语言切换后重建外观页配色主题下拉」的宿主转发，以及停靠卡片里两个宽度输入框的失焦提交。
/// </summary>
public partial class GeneralSettingsPage : UserControl
{
    private readonly GeneralSettingsViewModel _viewModel;

    public GeneralSettingsPage()
    {
        InitializeComponent();
        _viewModel = new GeneralSettingsViewModel();
        DataContext = _viewModel;

        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(Window.GetWindow(this), message, title);
        _viewModel.RefreshAppearanceThemes = () =>
            (Window.GetWindow(this) as SettingsWindow)?.RefreshAppearanceThemesForPages();

        // 构造里的首刷早于上面这些注入，这里补一次，让依赖注入能力的动作（提示框 / 外观页联动）立刻生效
        _viewModel.Load();
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读设置）</summary>
    public GeneralSettingsViewModel ViewModel => _viewModel;

    /// <summary>停靠卡片：侧栏宽度框失焦提交（回车提交走 KeyBinding）</summary>
    private void DockWidthBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DockSideViewModel side) side.ApplyWidth();
    }

    /// <summary>停靠卡片：浮动展开宽度框失焦提交（回车提交走 KeyBinding）</summary>
    private void DockHoverWidthBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is DockSideViewModel side) side.ApplyHoverWidth();
    }
}
