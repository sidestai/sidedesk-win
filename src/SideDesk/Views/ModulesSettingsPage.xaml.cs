using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Framework;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-数据看板页（[UI-2] #72 Stage 4d 第十二批）：状态与流程在
/// <see cref="ModulesSettingsViewModel"/>，本文件只做「需要窗口 / 宿主」的接线——
/// 确认与提示框、连接方式选择对话框、数据模板编辑器窗口、CDP 结果窗、市场入口、在线帮助。
/// </summary>
public partial class ModulesSettingsPage : UserControl
{
    private readonly ModulesSettingsViewModel _viewModel;

    public ModulesSettingsPage()
    {
        InitializeComponent();
        _viewModel = new ModulesSettingsViewModel();
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);

        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(owner(), message, title);

        _viewModel.PickDataMode = () =>
        {
            var dlg = new DataConnectionModeDialog { Owner = owner() };
            return dlg.ShowDialog() == true ? dlg.SelectedMode : null;
        };

        _viewModel.EditTemplateAsync = () =>
        {
            var win = new DataTemplateEditorWindow { Owner = owner() };
            return Task.FromResult(win.ShowDialog() == true);
        };

        _viewModel.ShowCdpResult = (title, text) =>
            new CdpTestResultWindow(title, text) { Owner = owner() }.ShowDialog();

        _viewModel.OpenMarket = () =>
            Windows.MarketWindow.Open("/data-template-market", Lang.T("market.dataTemplateMarket"));

        _viewModel.OpenHelp = OpenHelp;
    }

    /// <summary>供宿主设置窗口调用（导航到本页 / 外部数据变更后刷新）</summary>
    public ModulesSettingsViewModel ViewModel => _viewModel;

    /// <summary>CDP 端口失焦提交（回车的提交走 KeyBinding）</summary>
    private void CdpPortBox_LostFocus(object sender, RoutedEventArgs e) => _viewModel.ApplyCdpPort();

    /// <summary>打开在线帮助（按语言分流：中文站 / 国际站）</summary>
    private static void OpenHelp()
    {
        string helpUrl = Lang.Current.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "https://sidedesk.bigjing.com/help/card-databoard"
            : "https://sidesktop.com/help/card-databoard";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(helpUrl) { UseShellExecute = true });
        }
        catch
        {
            // 打不开浏览器不阻断（与整改前一致）
        }
    }
}
