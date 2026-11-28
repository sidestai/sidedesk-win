using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.Services.Plugins;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 插件宿主节点与插件卡数据源（[UI-2] #72 Stage 4e 第十批，**第二个兑现的 planned 节点**）。钉住：
/// ① 三条失败分支的文案与弱化样式（未指定 id / 未加载 / 建 UI 失败）；② 空 id 与未知 id 都返回
/// <c>TextBlock</c> 提示而**不抛**；③ 标题回退链（面板自定义标题 → 插件显示名 → 通用「插件」）；
/// ④ 真卡片端到端渲染（未加载的 id 走提示分支）。
///
/// <para><b>刻意不测</b>：成功宿主的路径 —— 那需要真实加载一个插件（DLL/HTML），属集成测试的地界。</para>
/// </summary>
public class PluginHostNodeTests
{
    private static void Sta(Action body)
    {
        // 渲染真实卡片会经组合根取服务（PluginHostNode.Create 的生产调用点不传 loader），
        // 而 AppContainer 是全局静态、AppContainerTests 会 Clear() —— 每个用例执行前注册（幂等）。
        SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.Plugins.PluginLoaderService());
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    [Fact]
    public void 未指定插件id_出弱化提示()
    {
        Sta(() =>
        {
            var el = PluginHostNode.Create("", new PluginLoaderService());
            var tip = Assert.IsType<TextBlock>(el);
            Assert.Equal(Lang.T("nativePanel.noPluginSpecified"), tip.Text);
            Assert.Equal(0.6d, tip.Opacity, 3);
            Assert.Equal(new Thickness(8), tip.Margin);
            Assert.IsNotType<SolidColorBrush>(tip.ReadLocalValue(TextBlock.ForegroundProperty));   // 走资源引用
        });
    }

    [Fact]
    public void 插件未加载_提示里带插件id_且不抛()
    {
        Sta(() =>
        {
            var el = PluginHostNode.Create("plugin-that-does-not-exist-9f3a", new PluginLoaderService());
            var tip = Assert.IsType<TextBlock>(el);
            Assert.Equal(Lang.TF("market.pluginNotLoaded", "plugin-that-does-not-exist-9f3a"), tip.Text);
            Assert.Equal(0.6d, tip.Opacity, 3);
        });
    }

    [Fact]
    public void 数据源_插件id直通与标题回退链()
    {
        // 面板自定义标题优先
        var custom = new PluginSource(new PanelItem { PluginId = "x", Title = "我的插件卡" }, new PluginLoaderService());
        Assert.True(custom.TryGet("pl.pluginId", out var id) && (string)id! == "x");
        Assert.True(custom.TryGet("pl.title", out var t1) && (string)t1! == "我的插件卡");

        // 未加载且无自定义标题 → 通用「插件」标题（旧实现的回退）
        var fallback = new PluginSource(new PanelItem { PluginId = "plugin-that-does-not-exist-9f3a" }, new PluginLoaderService());
        Assert.True(fallback.TryGet("pl.title", out var t2) && (string)t2! == Lang.T("common.pluginsEmoji"));

        // 无 id 也一样回退
        var noId = new PluginSource(new PanelItem(), new PluginLoaderService());
        Assert.True(noId.TryGet("pl.pluginId", out var id3) && (string)id3! == "");
        Assert.True(noId.TryGet("pl.title", out var t3) && (string)t3! == Lang.T("common.pluginsEmoji"));

        Assert.False(custom.TryGet("pl.nope", out _));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出提示与标题()
    {
        Sta(() =>
        {
            // 未加载的 id：节点画提示，标题走「通用插件」回退
            var item = new PanelItem { PluginId = "plugin-that-does-not-exist-9f3a" };
            var src = new PluginSource(item, new PluginLoaderService());
            var view = UiCardHost.Build("plugin", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var tip = Assert.IsType<TextBlock>(view!.Element);
            Assert.Equal(Lang.TF("market.pluginNotLoaded", item.PluginId), tip.Text);
            Assert.Equal(Lang.T("common.pluginsEmoji"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
