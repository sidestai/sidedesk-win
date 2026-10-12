using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Documents;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 声明式 UI 的**新节点**测试（#657 批 1：Markdown / Collapsible）。
///
/// <para>这两枚是"补框架而不是补渲染能力"的第一例：渲染器（<c>MarkdownFlowRenderer</c>）
/// 早就在随包里，缺的是把它暴露给声明式。所以这里钉的不是渲染质量，而是
/// **"声明能写到、校验器接受、渲染器真的把它变成元素"** 这条链。</para>
///
/// <para>渲染全程在自建 STA 线程上（与 <see cref="UiRendererTests"/> 同因：WPF 元素的建与改
/// 必须在同一 STA 线程）。</para>
/// </summary>
public sealed class AgentUiNodesTests
{
    private static readonly UiRegistries Reg = UiCardHost.Registries;

    private static void Sta(Action body)
    {
        // 渲染期经组合根取服务（ADR-0025），测试宿主没有 App.OnStartup 的装配 —— 幂等登记一次
        if (!SideDesk.Composition.AppContainer.IsRegistered<SideDesk.Settings>())
            SideDesk.Composition.AppContainer.Register(new SideDesk.Settings());
        SideDesk.Composition.AppContainer.Register(
            () => new SideDesk.Services.Plugins.PluginLoaderService());
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw error;
    }

    private static UiNode Node(string type,
        Dictionary<string, string>? props = null, List<UiNode>? children = null,
        Dictionary<string, string>? events = null) =>
        new(type,
            props ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            events ?? new Dictionary<string, string>(StringComparer.Ordinal),
            children ?? new List<UiNode>(),
            null);

    /// <summary>最小的数据源替身（只要能把 <c>{path}</c> 解出来）。</summary>
    private sealed class Src : IUiDataSource
    {
        private readonly Dictionary<string, object?> _v = new(StringComparer.Ordinal) { ["draft"] = "草稿" };
        public event Action? Changed;
        public bool TryGet(string path, out object? value) => _v.TryGetValue(path, out value);
        public void Raise() => Changed?.Invoke();
    }

    private static UiDocument Doc(UiNode root) =>
        new() { Id = "agentui", Title = "@common.add", Root = root, Source = "test" };

    /// <summary>把渲染出来的整棵树摊平（找深层节点用）。</summary>
    private static IEnumerable<System.Windows.DependencyObject> Walk(System.Windows.DependencyObject root)
    {
        yield return root;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
            foreach (var d in Walk(child))
                yield return d;
    }

    [Fact]
    public void 新节点_在可渲染白名单里()
    {
        Assert.Contains("Markdown", UiRenderer.RenderableTypes);
        Assert.Contains("Collapsible", UiRenderer.RenderableTypes);
    }

    [Fact]
    public void Markdown_声明过校验并被渲染成流文档()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"Markdown","props":{"text":"{markdown}"}}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var doc = Doc(Node("Markdown", new() { ["text"] = "# 标题\n\n正文" }));
            using var view = UiRenderer.Build(doc, Reg, null, null);

            var viewer = Walk(view!.Element).OfType<FlowDocumentScrollViewer>().Single();
            // 真的变成了流文档，且带了内容（不是空壳）
            Assert.NotNull(viewer.Document);
            Assert.NotEmpty(viewer.Document!.Blocks);
        });
    }

    [Fact]
    public void Collapsible_声明过校验_open给初值_子节点进内容区()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"Collapsible","props":{"label":"@common.add","open":"true"},
              "children":[{"type":"Text","props":{"text":"{line}"}}]}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var doc = Doc(Node("Collapsible",
                new() { ["label"] = "工具调用", ["open"] = "true" },
                new List<UiNode> { Node("Text", new() { ["text"] = "过程" }) }));
            using var view = UiRenderer.Build(doc, Reg, null, null);

            var expander = Walk(view!.Element).OfType<Expander>().Single();
            Assert.True(expander.IsExpanded);          // open: "true" → 构建时展开
            Assert.Equal("工具调用", expander.Header);
            Assert.NotNull(expander.Content);          // 子节点落在了内容区
        });
    }

    [Fact]
    public void Collapsible_默认收起()
    {
        Sta(() =>
        {
            var doc = Doc(Node("Collapsible", new() { ["label"] = "详情" },
                new List<UiNode> { Node("Text", new() { ["text"] = "x" }) }));
            using var view = UiRenderer.Build(doc, Reg, null, null);

            Assert.False(Walk(view!.Element).OfType<Expander>().Single().IsExpanded);
        });
    }

    [Fact]
    public void TextBox_声明过校验_初值经绑定进入()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"TextBox","props":{"value":"{draft}","placeholder":"@common.add"},
              "events":{"submit":"ask","input":"draft-changed"}}}
            """;
        // submit / input 是本次新增的事件名，必须被校验器认下
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var src = new Src();
            var doc = Doc(Node("TextBox",
                new() { ["value"] = "{draft}", ["placeholder"] = "@common.add" },
                events: new() { ["submit"] = "ask", ["input"] = "draft-changed" }));
            using var view = UiRenderer.Build(doc, Reg, src, null);

            var box = Walk(view!.Element).OfType<TextBox>().Single();
            Assert.Equal("草稿", box.Text);       // {draft} 经数据源进来了
            Assert.NotNull(box.ToolTip);          // placeholder 在 v1 落到 ToolTip
        });
    }

    [Fact]
    public void TextBox_未注册动作不抛()
    {
        Sta(() =>
        {
            var doc = Doc(Node("TextBox", new() { ["value"] = "{draft}" },
                events: new() { ["submit"] = "ask" }));
            using var view = UiRenderer.Build(doc, Reg, new Src(), null);   // actions = null

            Assert.NotNull(Walk(view!.Element).OfType<TextBox>().Single());
        });
    }

    [Fact]
    public void 带值动作_值真的交到宿主手里()
    {
        string? got = null;
        var host = new DelegateUiActionHost((action, value) => { got = value; return true; });

        Assert.True(host.TryInvoke("ask", "今天天气"));
        Assert.Equal("今天天气", got);

        // 无值调用仍走同一条处理器（value = null），既有宿主零改动
        Assert.True(host.TryInvoke("ping"));
        Assert.Null(got);
    }

    [Fact]
    public void 带值动作_旧式宿主收到无值调用不受影响()
    {
        var actions = new List<string>();
        var host = new DelegateUiActionHost(action => { actions.Add(action); return true; });

        // 默认实现丢弃 value 回落无值调用——旧实现不会因为新节点而行为变化
        Assert.True(host.TryInvoke("ask", "被丢弃"));
        Assert.Equal(new[] { "ask" }, actions);
    }
}
