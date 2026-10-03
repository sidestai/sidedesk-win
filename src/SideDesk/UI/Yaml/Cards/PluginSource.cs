using System;
using SideDesk.Models;
using SideDesk.Services.Plugins;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 插件卡片的数据源：暴露插件 id 与卡片标题（标题优先级沿旧实现：面板自定义标题优先，
/// 否则插件显示名，插件没加载时用通用的「插件」标题）。
/// </summary>
public sealed class PluginSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly PluginLoaderService? _loader;

    /// <param name="loader">插件加载服务；默认经组合根取用（ADR-0025），测试可传参以避免依赖全局容器</param>
    public PluginSource(PanelItem item, PluginLoaderService? loader = null)
    {
        _item = item;
        _loader = loader;
    }

    /// <summary>插件加载/卸载由宿主的面板增删驱动（重绘时重新取 UI），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "pl.pluginId":
                value = _item.PluginId ?? "";
                return true;
            case "pl.title":
                value = Title();
                return true;
            default:
                value = null;
                return false;
        }
    }

    private string Title()
    {
        if (!string.IsNullOrEmpty(_item.Title)) return _item.Title;
        var plugin = string.IsNullOrEmpty(_item.PluginId)
            ? null
            : (_loader ?? Composition.AppContainer.Resolve<PluginLoaderService>()).GetPlugin(_item.PluginId);
        return plugin != null
            ? PluginIcons.Title(plugin.Config)
            : Framework.Lang.T("common.pluginsEmoji");
    }
}
