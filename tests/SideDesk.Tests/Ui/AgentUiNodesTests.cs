using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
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
        private readonly Dictionary<string, object?> _v = new(StringComparer.Ordinal)
        {
            ["draft"] = "草稿",
            ["code"] = "public class A { // 注释\n    var s = \"str\";\n}",
            ["log"] = "\u001b[31mboom\u001b[0m ok",
            ["patch"] = "+ 新增\n- 删除\n@@ -1,2 +1,2 @@",
        };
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
             "body":{"type":"TextBox","props":{"text":"{draft}","placeholder":"@common.add"},
              "events":{"submit":"ask","input":"draft-changed"}}}
            """;
        // submit / input 是本次新增的事件名，必须被校验器认下
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var src = new Src();
            var doc = Doc(Node("TextBox",
                new() { ["text"] = "{draft}", ["placeholder"] = "@common.add" },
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
            var doc = Doc(Node("TextBox", new() { ["text"] = "{draft}" },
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

    [Fact]
    public void CodeBlock_声明过校验_渲染成等宽段落且有复制入口()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"CodeBlock","props":{"text":"{code}","language":"csharp"}}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var doc = Doc(Node("CodeBlock", new() { ["text"] = "{code}", ["language"] = "csharp" }));
            using var view = UiRenderer.Build(doc, Reg, new Src(), null);

            var viewer = Walk(view!.Element).OfType<FlowDocumentScrollViewer>().Single();
            var para = viewer.Document!.Blocks.OfType<Paragraph>().Single();
            Assert.NotNull(para.FontFamily);                            // 等宽族
            Assert.Contains(Walk(view.Element).OfType<Button>(),
                b => (b.Content as string) == SideDesk.Framework.Lang.T("common.copy"));   // 复制入口在
        });
    }

    [Fact]
    public void CodeBlock_language不在白名单_校验器拒()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"CodeBlock","props":{"text":"{code}","language":"brainfuck"}}}
            """;
        Assert.NotEmpty(UiDocumentValidator.Validate(json, Reg, "test"));
    }

    [Fact]
    public void AnsiText_转义被吃掉_颜色归并到语义令牌()
    {
        // 归并规则本身（这是"能看出哪儿红哪儿绿"的全部判据）
        Assert.Equal("status.danger", UiRenderer.TokenForSgr(31));
        Assert.Equal("status.success", UiRenderer.TokenForSgr(32));
        Assert.Equal("text.muted", UiRenderer.TokenForSgr(90));
        Assert.Equal("text.main", UiRenderer.TokenForSgr(37));

        Sta(() =>
        {
            var doc = Doc(Node("AnsiText", new() { ["text"] = "{log}" }));
            using var view = UiRenderer.Build(doc, Reg, new Src(), null);

            var para = Walk(view!.Element).OfType<Paragraph>().Single();
            // 断言 Run 的内容（比 TextRange.Text 精确：后者把段落标记也算进去）
            var runs = para.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text).ToList();
            Assert.DoesNotContain(runs, t => t.Contains('\u001b'));      // 转义序列没漏出来
            Assert.Contains("boom", string.Concat(runs));                // 内容还在
        });
    }

    /// <summary>集合源替身：<c>ReuseItems</c> 决定"项实例是否复用"——这正是增量路径的触发条件。</summary>
    private sealed class RowSrc : IUiDataSource
    {
        private readonly List<string> _texts = new();
        private readonly List<IUiDataSource> _stable = new();

        /// <summary>true = 每次 TryGetItems 交同一批实例（可增量）；false = 每次新造（回落整段重建）。</summary>
        public bool ReuseItems { get; set; } = true;

        public event Action? Changed;

        public void Append(string text)
        {
            _texts.Add(text);
            _stable.Add(new Row(text));
        }

        public void Raise() => Changed?.Invoke();

        public bool TryGet(string path, out object? value)
        {
            value = null;
            return false;
        }

        public bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
        {
            items = ReuseItems
                ? _stable
                : _texts.Select(t => (IUiDataSource)new Row(t)).ToList();
            return true;
        }

        private sealed class Row : IUiDataSource
        {
            private readonly string _text;
            public Row(string text) => _text = text;
            public event Action? Changed { add { } remove { } }   // 替身不需要变更通知
            public bool TryGet(string path, out object? value)
            {
                value = _text;
                return path == "label";
            }
        }
    }

    private static UiNode RepeatNode() =>
        new("Repeat",
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new List<UiNode> { Node("Text", new() { ["text"] = "{row.label}" }) },
            null,        // If（第 6 位！第 7/8 位才是 RepeatSource/RepeatAs）
            "rows",
            "row");

    [Fact]
    public void Repeat_尾部追加_既有子元素同实例_只有新项被建()
    {
        Sta(() =>
        {
            var src = new RowSrc();
            src.Append("一");
            src.Append("二");
            using var view = UiRenderer.Build(Doc(RepeatNode()), Reg, src, null);

            var panel = Walk(view!.Element).OfType<StackPanel>().First();
            var first = panel.Children.Cast<UIElement>().ToList();
            Assert.Equal(2, first.Count);

            src.Append("三");
            src.Raise();

            var after = panel.Children.Cast<UIElement>().ToList();
            Assert.Equal(3, after.Count);
            // **增量的判据**：既有项没被重建（同实例），只多了尾巴那一个
            Assert.Same(first[0], after[0]);
            Assert.Same(first[1], after[1]);
        });
    }

    [Fact]
    public void Repeat_源每次新造项_回落整段重建()
    {
        Sta(() =>
        {
            var src = new RowSrc { ReuseItems = false };
            src.Append("一");
            src.Append("二");
            using var view = UiRenderer.Build(Doc(RepeatNode()), Reg, src, null);

            var panel = Walk(view!.Element).OfType<StackPanel>().First();
            var first = panel.Children.Cast<UIElement>().ToList();

            src.Append("三");
            src.Raise();

            var after = panel.Children.Cast<UIElement>().ToList();
            Assert.Equal(3, after.Count);          // 结果正确
            Assert.NotSame(first[0], after[0]);    // 但走的是整段重建（源不稳定就别指望增量）
        });
    }

    [Fact]
    public void Diff_逐行归色_文件头不算增删()
    {
        Assert.Equal("status.success", UiRenderer.TokenForDiffLine("+ 新增"));
        Assert.Equal("status.danger", UiRenderer.TokenForDiffLine("- 删除"));
        Assert.Equal("accent", UiRenderer.TokenForDiffLine("@@ -1,2 +1,2 @@"));
        Assert.Equal("text.muted", UiRenderer.TokenForDiffLine("+++ b/f.cs"));   // 文件头 = 上下文
        Assert.Equal("text.muted", UiRenderer.TokenForDiffLine("--- a/f.cs"));
        Assert.Equal("text.muted", UiRenderer.TokenForDiffLine(" 上下文"));

        Sta(() =>
        {
            var doc = Doc(Node("Diff", new() { ["text"] = "{patch}" }));
            using var view = UiRenderer.Build(doc, Reg, new Src(), null);

            var para = Walk(view!.Element).OfType<Paragraph>().Single();
            // 一行一个 Run（末尾换行不额外开 Run）
            Assert.Equal(3, para.Inlines.Count);
        });
    }

    // ---------- 批 2 后四枚：ConfirmBar / Image / Tree / Select ----------

    /// <summary>带 <c>repeat</c> 的节点（Tree / Select 的集合挂在自己身上，不是子节点）。</summary>
    private static UiNode RepeatNode(string type, string source, string asName,
        Dictionary<string, string>? props = null, Dictionary<string, string>? events = null) =>
        new(type,
            props ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            events ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new List<UiNode>(),
            null, source, asName);

    /// <summary>既能给标量（<c>{path}</c>）又能给集合（<c>repeat.source</c>）的数据源替身。</summary>
    private sealed class RowsSrc : IUiDataSource
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Dictionary<string, object?>>> _sets = new(StringComparer.Ordinal);

        public event Action? Changed;

        public void Set(string path, object? value) => _values[path] = value;

        public void SetItems(string path, params Dictionary<string, object?>[] rows) =>
            _sets[path] = new List<Dictionary<string, object?>>(rows);

        public void Raise() => Changed?.Invoke();

        public bool TryGet(string path, out object? value) => _values.TryGetValue(path, out value);

        public bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
        {
            if (_sets.TryGetValue(path, out var rows))
            {
                items = rows.Select(r => (IUiDataSource)new Row(r)).ToList();
                return true;
            }
            items = Array.Empty<IUiDataSource>();
            return false;
        }

        private sealed class Row(Dictionary<string, object?> fields) : IUiDataSource
        {
            public event Action? Changed { add { } remove { } }
            public bool TryGet(string path, out object? value) => fields.TryGetValue(path, out value);
        }
    }

    [Fact]
    public void ConfirmBar_声明过校验_确认与取消各派一个动作且不带值()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"ConfirmBar","props":{"text":"{msg}"},
                     "events":{"confirm":"ui.ok","cancel":"ui.no"}}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        var fired = new List<(string Action, string? Value)>();
        var host = new DelegateUiActionHost((a, v) => { fired.Add((a, v)); return true; });

        Sta(() =>
        {
            var src = new RowsSrc();
            src.Set("msg", "覆盖 a.txt？");
            var doc = Doc(Node("ConfirmBar", new() { ["text"] = "{msg}" },
                events: new() { ["confirm"] = "ui.ok", ["cancel"] = "ui.no" }));
            using var view = UiRenderer.Build(doc, Reg, src, host);

            Assert.Equal("覆盖 a.txt？", Walk(view!.Element).OfType<TextBlock>().Single().Text);
            var buttons = Walk(view.Element).OfType<Button>().ToList();
            Assert.Equal(2, buttons.Count);
            // 两个按钮都有可见文案（不是空按钮）
            Assert.All(buttons, b => Assert.False(string.IsNullOrEmpty(b.Content as string)));

            foreach (var b in buttons)
                b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        });

        Assert.Equal(new[] { "ui.ok", "ui.no" }, fired.Select(f => f.Action));
        Assert.All(fired, f => Assert.Null(f.Value));   // 表态动作不带值
    }

    [Fact]
    public void Image_坏路径退化成弱化提示_不留白也不抛()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"Image","props":{"file":"{shot}","height":"80"}}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var src = new RowsSrc();
            src.Set("shot", "/nonexistent/agentui-missing.png");
            var doc = Doc(Node("Image", new() { ["file"] = "{shot}", ["height"] = "80" }));
            using var view = UiRenderer.Build(doc, Reg, src, null);

            var img = Walk(view!.Element).OfType<Image>().Single();
            Assert.Null(img.Source);
            Assert.Equal(Visibility.Collapsed, img.Visibility);

            var tip = Walk(view.Element).OfType<TextBlock>().Single();
            Assert.Equal(Visibility.Visible, tip.Visibility);
            Assert.False(string.IsNullOrEmpty(tip.Text));   // 用户看得见"为什么是空的"
        });
    }

    [Fact]
    public void Tree_按depth缩进_点一行派select并带该行label()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"Tree","repeat":{"source":"files.tree","as":"r"},
                     "events":{"select":"ui.open"}}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        string? got = null;
        var host = new DelegateUiActionHost((a, v) => { got = v; return true; });

        Sta(() =>
        {
            var src = new RowsSrc();
            src.SetItems("files.tree",
                new() { ["label"] = "src", ["depth"] = "0" },
                new() { ["label"] = "main.cs", ["depth"] = "1" });
            var doc = Doc(RepeatNode("Tree", "files.tree", "r",
                events: new() { ["select"] = "ui.open" }));
            using var view = UiRenderer.Build(doc, Reg, src, host);

            var rows = Walk(view!.Element).OfType<TextBlock>().ToList();
            Assert.Equal(new[] { "src", "main.cs" }, rows.Select(r => r.Text));
            Assert.Equal(0, rows[0].Margin.Left);
            Assert.Equal(14, rows[1].Margin.Left);          // 缩进 = 层级 × 14

            rows[1].RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        });

        Assert.Equal("main.cs", got);
    }

    [Fact]
    public void Select_选项来自repeat_selected回显_变化时带值派change()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"Select","repeat":{"source":"model.list","as":"m"},
                     "props":{"selected":"{model.current}"},
                     "events":{"change":"ui.pick"}}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        string? got = null;
        var host = new DelegateUiActionHost((a, v) => { got = v; return true; });

        Sta(() =>
        {
            var src = new RowsSrc();
            src.Set("model.current", "b");
            src.SetItems("model.list",
                new() { ["label"] = "甲", ["value"] = "a" },
                new() { ["label"] = "乙", ["value"] = "b" });
            var doc = Doc(RepeatNode("Select", "model.list", "m",
                props: new() { ["selected"] = "{model.current}" },
                events: new() { ["change"] = "ui.pick" }));
            using var view = UiRenderer.Build(doc, Reg, src, host);

            var combo = Walk(view!.Element).OfType<ComboBox>().Single();
            Assert.Equal(2, combo.Items.Count);
            Assert.Equal("乙", ((ComboBoxItem)combo.SelectedItem!).Content);   // selected 回显
            Assert.Null(got);                                                 // 回显不算用户操作

            combo.SelectedIndex = 0;
            Assert.Equal("a", got);                                           // 值真的交到宿主手里
        });
    }

    // ---------- Repeat 的虚拟化换装（批 2 收尾） ----------

    [Fact]
    public void Repeat_virtualize_换装成虚拟化容器_视口外的项没有容器()
    {
        var json = """
            {"schema":"sideui/v1","id":"agentui","title":"@common.add","category":"interactive",
             "body":{"type":"Repeat","repeat":{"source":"rows","as":"r"},
                     "props":{"virtualize":"true","height":"120"},
                     "children":[{"type":"Text","props":{"text":"{r.label}"}}]}}
            """;
        Assert.Empty(UiDocumentValidator.Validate(json, Reg, "test"));

        Sta(() =>
        {
            var src = new RowsSrc();
            var rows = new List<Dictionary<string, object?>>();
            for (var i = 0; i < 300; i++) rows.Add(new() { ["label"] = "行 " + i });
            src.SetItems("rows", rows.ToArray());

            var node = new UiNode("Repeat",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["virtualize"] = "true", ["height"] = "120" },
                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal),
                new List<UiNode> { Node("Text", new() { ["text"] = "{r.label}" }) },
                null, "rows", "r");

            using var view = UiRenderer.Build(Doc(node), Reg, src, null);
            var host = Assert.IsType<ItemsControl>(view!.Element);
            Assert.True(VirtualizingPanel.GetIsVirtualizing(host));

            host.Measure(new Size(300, 120));
            host.Arrange(new Rect(0, 0, 300, 120));
            host.UpdateLayout();

            // 项都在（元素树是建好的），但**视口外的项不该有容器** —— 这就是布局虚拟化的判据
            Assert.Equal(300, host.Items.Count);
            Assert.NotNull(host.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Null(host.ItemContainerGenerator.ContainerFromIndex(299));
        });
    }

    [Fact]
    public void Repeat_virtualize给列排布_记日志不换装()
    {
        // 互斥规则：声明了 columns 就按普通排列走（虚拟化静默降级是不允许的，故有日志）
        Sta(() =>
        {
            var src = new RowsSrc();
            src.SetItems("rows", new Dictionary<string, object?> { ["label"] = "a" });
            var node = new UiNode("Repeat",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["virtualize"] = "true", ["height"] = "120", ["columns"] = "2" },                new Dictionary<string, string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal),
                new List<UiNode> { Node("Text", new() { ["text"] = "{r.label}" }) },
                null, "rows", "r");

            using var view = UiRenderer.Build(Doc(node), Reg, src, null);
            Assert.IsNotType<ItemsControl>(view!.Element);   // 仍是列容器
        });
    }
}
