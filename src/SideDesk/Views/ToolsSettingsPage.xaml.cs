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

        // 第三方模块区（#708）：工具面板与悬浮窗由这里接线——段 VM 不直接构造窗口。
        // 走 ModuleSurfaceHost 而不是直接 new（#774）：单实例语义与 ui.open 共用同一条路，
        // 否则「手点」与「模块自己请求」会是两套行为（一个能聚焦已有窗口、一个会开出第二个）。
        _viewModel.ModuleTools.OpenModuleTool = m =>
            SideDesk.Windows.ModuleSurfaceHost.OpenFromUi(m, SideDesk.Models.ModuleMounts.Tool, Window.GetWindow(this));
        _viewModel.ModuleTools.OpenModuleOverlay = m =>
            SideDesk.Windows.ModuleSurfaceHost.OpenFromUi(m, SideDesk.Models.ModuleMounts.Overlay, Window.GetWindow(this));

        // WebSocket 客户端查看窗（#440 接回：2026-08-12 起无入口，浏览器扩展连接诊断用）
        _viewModel.OpenWsClientsRequested = () => new WsClientsWindow().Show();
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读设置与服务状态）</summary>
    public ToolsSettingsViewModel ViewModel => _viewModel;

    /// <summary>端口输入框失焦：提交校验（回车由 KeyBinding 触发同一命令）</summary>
    private void HttpPortBox_LostFocus(object sender, RoutedEventArgs e) => _viewModel.ApplyHttpPort();
}
