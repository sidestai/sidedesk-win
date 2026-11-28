using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services.Plugins;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 插件宿主（宿主自绘节点，[UI-2] #72 Stage 4e 第十批）：把插件自己的 UI 元素（松散 XAML、native 控件或
/// HTML 宿主控件）直接摆进卡片内容区。这是注册表里 <c>planned</c> 的 <c>PluginHost</c> 节点的实现 ——
/// 第二个被兑现的预规划节点（第一个是 <c>WebView</c>）。
///
/// <para><b>三条失败分支画成弱化提示</b>（种类与旧实现逐字一致）：未指定插件 id / 插件未加载（带 id）/
/// 建 UI 失败。文案与样式走 token，不出现资源键字面量。</para>
///
/// <para><b>刻意不自持释放</b>：插件 UI 的生命周期归加载器 —— 面板被移除时
/// <c>PluginLoaderService.UnloadPlugin</c> 会把插件创建过的 UI 从可视化树摘掉、通知 <c>OnUnloaded</c>、
/// 卸载程序集加载上下文。节点若再登记一次释放就会双重释放（且重绘并不释放，这是现状语义，沿用）。</para>
/// </summary>
public sealed class PluginHostNode
{
    private PluginHostNode() { }

    /// <summary>工厂：按插件 id 取 UI；取不到时返回对应的弱化提示（绝不抛）。</summary>
    /// <param name="loader">插件加载服务；默认经组合根取用（ADR-0025），测试可传参以避免依赖全局容器</param>
    public static UIElement Create(string pluginId, PluginLoaderService? loader = null)
    {
        if (string.IsNullOrEmpty(pluginId))
            return Tip(Framework.Lang.T("nativePanel.noPluginSpecified"));

        loader ??= Composition.AppContainer.Resolve<PluginLoaderService>();
        var plugin = loader.GetPlugin(pluginId);
        if (plugin == null)
            return Tip(Framework.Lang.TF("market.pluginNotLoaded", pluginId));

        var ui = loader.CreatePluginUI(pluginId);
        if (ui == null)
            return Tip(Framework.Lang.T("market.createPluginUiFailed"));

        return ui;
    }

    /// <summary>弱化提示（旧实现的失败文案样式：弱化文字色、不透明度 0.6、边距 8）</summary>
    private static TextBlock Tip(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            Opacity = 0.6,
            Margin = new Thickness(8)
        };
        UiTokens.SetBrush(tb, TextBlock.ForegroundProperty, "text.muted");
        return tb;
    }
}
