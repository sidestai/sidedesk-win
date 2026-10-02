using System.Windows.Controls;

namespace SideDesk.Controls;

/// <summary>
/// 通知系统测试面板（[UI-2] #72 Stage 4d）：每种通知形态一个演示按钮，载荷由
/// <see cref="ViewModels.NotificationTestViewModel"/> 构造。
/// <para>
/// 面板本身无状态、无事件，DataContext 由宿主页注入；揭示时机（开发者页连按 10 次 F12）
/// 由 <see cref="ViewModels.DeveloperSettingsViewModel.IsTestPanelVisible"/> 决定。
/// </para>
/// </summary>
public partial class NotificationTestPanel : UserControl
{
    public NotificationTestPanel() => InitializeComponent();
}
