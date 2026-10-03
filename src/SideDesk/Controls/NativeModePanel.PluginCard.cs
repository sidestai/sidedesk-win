using System.Windows;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.Controls;

/// <summary>
/// 「插件」卡片的宿主侧（[UI-2] #72 Stage 4e 第十批）：构建声明式卡片
/// （<c>resources/ui/cards/plugin.yaml</c>）+ 宿主自绘节点 <see cref="Nodes.PluginHostNode"/>。
///
/// <para>插件 UI 的取得与三条失败分支的提示都在节点里；标题来自声明的绑定槽
/// （面板自定义标题优先，否则插件显示名，插件没加载时用通用的「插件」标题 —— 与旧实现同一回退链）。
/// 本卡**没有其它宿主行为**：插件的设置与卸载分别走工具栏入口与面板移除路径（后者会触发
/// <c>PluginLoaderService.UnloadPlugin</c>，插件 UI 的生命周期归加载器）。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片未引用宿主的私有状态名，但已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildPluginCard(PanelItem item)
    {
        var source = new PluginSource(item);
        var view = UiCardHost.Build("plugin", source, null, out var reason);
        if (view == null)
            return WrapWidget(Framework.Lang.T("common.pluginsEmoji"), DeclFailedTip("plugin", reason), item);

        return WrapWidget(UiCardHost.ResolveTitle(view.Document, source), view.Element, item);
    }
}
