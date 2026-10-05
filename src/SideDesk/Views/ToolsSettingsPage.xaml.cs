using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-工具页（[UI-2] #72 Stage 4d 第九批）：状态与流程在
/// <see cref="ToolsSettingsViewModel"/>，本文件只做两处窗口接线——
/// 「任务栏标题锁定」规则挑选窗口，以及端口输入框失焦时提交（回车走 Bindings 里的 KeyBinding）。
/// </summary>
public partial class ToolsSettingsPage : UserControl
{
    private readonly ToolsSettingsViewModel _viewModel;

    public ToolsSettingsPage()
    {
        InitializeComponent();
        _viewModel = new ToolsSettingsViewModel();
        DataContext = _viewModel;

        _viewModel.OpenTitleLockPicker = () =>
            new TitleLockPickerWindow { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读设置与服务状态）</summary>
    public ToolsSettingsViewModel ViewModel => _viewModel;

    /// <summary>端口输入框失焦：提交校验（回车由 KeyBinding 触发同一命令）</summary>
    private void HttpPortBox_LostFocus(object sender, RoutedEventArgs e) => _viewModel.ApplyHttpPort();
}
