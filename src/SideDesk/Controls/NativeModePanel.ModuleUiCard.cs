using System.Windows;
using SideDesk.Models;
using SideDesk.UI;

namespace SideDesk.Controls;

/// <summary>
/// 「模块卡」的宿主侧（#657 批 2）：内容构建体在 <see cref="ModuleUiCardBuilder"/>（UI 层），
/// 本分片只做面板级的包裹与添加入口——面板类在巨类冻结名单里（ADR-0011 只减不增）。
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildModuleUiCard(PanelItem item)
    {
        var (title, content) = ModuleUiCardBuilder.Build(item, RenderPanels);
        return WrapWidget(title, content, item,
            actionMenu: ModuleUiCardBuilder.BuildPicker(item, RenderPanels, () => _configManager?.Save()));
    }

    /// <summary>添加一张模块卡：模块随后经右键菜单选择。</summary>
    private void AddModuleUiPanel_Click(object sender, RoutedEventArgs e)
    {
        if (_currentWindowConfig == null || _configManager == null) return;
        AddTopLevelPanel(new PanelItem { Type = PanelType.ModuleUi, Title = Framework.Lang.T("nativePanel.moduleUi") });
    }
}
