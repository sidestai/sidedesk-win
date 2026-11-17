using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui
{
    /// <summary>
    /// 渲染器的行为测试（ADR-0017 §6 的权威道下半）。
    ///
    /// <para><b>为什么整个测试体跑在自建 STA 线程上</b>：两个理由，都踩过 ——
    /// ① WPF 元素有**线程亲和性**，在 A 线程建、B 线程读会抛
    /// "调用线程无法访问此对象"（第一版就是这样红的）；
    /// ② 渲染器的数据变化回调经 <c>Dispatcher.BeginInvoke</c> 切回 UI 线程，而测试里没有消息循环，
    /// 于是"数据变了会不会重绘"根本验不到。把建、改、断言放在同一个 STA 线程上，两个问题一起消失 ——
    /// 这也正是真实应用里 UI 线程的样子。</para>
    ///
    /// <para><b>这些测试替掉了什么</b>：计划写明"迁移期间 UI 无自动化回归"，外观与行为**必须人工核对**。
    /// 这里能机器验的是：节点真的建得出来、绑定真的通、数据变化真的会重绘、
    /// token 真的走动态资源引用而不是硬编码画刷。**外观对不对，这里验不了**，不要误读。</para>
    /// </summary>
    public class UiRendererTests
    {
        // 本组用例会渲染真实节点/数据源，渲染期经组合根取服务（ADR-0025），
        // 而测试宿主没有 App.OnStartup 的装配 —— 在静态构造里登记一次（幂等，且这些服务的构造无副作用）。
        static UiRendererTests()
        {
            SideDesk.Composition.AppContainer.Register(new SideDesk.Settings());   // #334：DataPollingService 构造注入 Settings
            SideDesk.Composition.AppContainer.Register(new SideDesk.Models.ProgramRegistryManager());   // #334：DataPollingService 构造注入 ProgramRegistryManager
            SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.DataPollingService(
                SideDesk.Composition.AppContainer.Resolve<SideDesk.Settings>(),
                SideDesk.Composition.AppContainer.Resolve<SideDesk.Models.ProgramRegistryManager>()));
            SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.BackendWebSocketService());   // DataPollingService 的构造会订阅后端 WS（#270 批次 1）
            SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.Plugins.PluginLoaderService());
        }

        private static readonly UiRegistries Reg = UiCardHost.Registries;

        /// <summary>在自建 STA 线程上跑完整个测试体（建元素 + 断言都在同一线程）</summary>
        private static void Sta(Action body)
        {
            // 双保险：AppContainerTests 会 Clear() 全局登记（它自身用例需要隔离），并行跑时可能清掉静态构造里
            // 的注册 —— 每个用例执行前再登记一次（幂等），使渲染期解析容器始终可用。
            if (!SideDesk.Composition.AppContainer.IsRegistered<SideDesk.Settings>())
                SideDesk.Composition.AppContainer.Register(new SideDesk.Settings());
            if (!SideDesk.Composition.AppContainer.IsRegistered<SideDesk.Models.ProgramRegistryManager>())
                SideDesk.Composition.AppContainer.Register(new SideDesk.Models.ProgramRegistryManager());
            SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.DataPollingService(
                SideDesk.Composition.AppContainer.Resolve<SideDesk.Settings>(),
                SideDesk.Composition.AppContainer.Resolve<SideDesk.Models.ProgramRegistryManager>()));
            SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.BackendWebSocketService());   // DataPollingService 的构造会订阅后端 WS（#270 批次 1）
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
            if (error != null) throw error;
        }

        private static string RepoRoot()
        {
            var d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "SideDesk.slnx")))
                d = Directory.GetParent(d)?.FullName;
            Assert.NotNull(d);
            return d!;
        }

        private static UiNode Node(string type,
            Dictionary<string, string>? props = null,
            Dictionary<string, string>? bind = null,
            Dictionary<string, string>? events = null,
            List<UiNode>? children = null) =>
            new(type,
                props ?? new Dictionary<string, string>(StringComparer.Ordinal),
                bind ?? new Dictionary<string, string>(StringComparer.Ordinal),
                events ?? new Dictionary<string, string>(StringComparer.Ordinal),
                children ?? new List<UiNode>(),
                null);

        private static UiDocument Doc(UiNode root, string title = "@common.add") =>
            new() { Id = "test", Title = title, Root = root, Source = "test" };

        /// <summary>跨所有项共享的取值计数器（证明"重求值动作不积压"用它，见下）</summary>
        private sealed class Counter { public int N; }

        private sealed class FakeSource : IUiDataSource
        {
            public readonly Dictionary<string, object?> Values = new(StringComparer.Ordinal);
            public readonly Dictionary<string, IReadOnlyList<IUiDataSource>> Items = new(StringComparer.Ordinal);
            public readonly List<string> Asked = new();
            public event Action? Changed;
            public bool TryGet(string path, out object? value)
            {
                Asked.Add(path);
                if (Values.TryGetValue(path, out value)) return true;
                value = null;
                return false;
            }
            public bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
                => Items.TryGetValue(path, out items!) || SetEmpty(out items);

            private static bool SetEmpty(out IReadOnlyList<IUiDataSource> items)
            {
                items = Array.Empty<IUiDataSource>();
                return false;
            }
            public void Raise() => Changed?.Invoke();
        }

        /// <summary>集合里的一项：按字段名取值</summary>
        /// <summary>
        /// 集合里的一项。<paramref name="shared"/> 是**跨所有项共享**的计数器 —— 必须是共享的：
        /// 过期的重求值动作指向的是**旧项**，只量当前那一项的计数根本看不见它们（第一版就是这么错的）。
        /// </summary>
        private sealed class ItemSource : IUiDataSource
        {
            private readonly Dictionary<string, object?> _v;
            private readonly Counter _shared;
            public ItemSource(Dictionary<string, object?> v, Counter shared) { _v = v; _shared = shared; }
            public event Action? Changed { add { } remove { } }
            public bool TryGet(string path, out object? value)
            {
                _shared.N++;
                return _v.TryGetValue(path, out value);
            }
        }

        // ---------- 每个已注册节点都必须真的建得出来 ----------

        [Fact]
        public void 每个已注册节点都能渲染_且产出预期控件类型()
        {
            var expected = new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                ["Stack"] = typeof(StackPanel),
                ["Grid"] = typeof(System.Windows.Controls.Primitives.UniformGrid),
                ["Section"] = typeof(StackPanel),
                ["Text"] = typeof(TextBlock),
                ["Icon"] = typeof(Emoji.Wpf.TextBlock),
                ["Meter"] = typeof(ProgressBar),
                ["Repeat"] = typeof(StackPanel),
                ["Box"] = typeof(System.Windows.Controls.Border),
                ["SignalLightBoard"] = typeof(StackPanel),
                ["Carousel"] = typeof(System.Windows.Controls.Grid),
                ["RatioBar"] = typeof(System.Windows.Controls.Border),
                ["PieChart"] = typeof(System.Windows.Controls.Canvas),
                ["MetricCard"] = typeof(Button),
                ["Button"] = typeof(Button),
                ["Toggle"] = typeof(CheckBox),
                ["PomodoroTimer"] = typeof(SideDesk.UI.Yaml.Nodes.PomodoroTimerNode),
                ["StickyBoard"] = typeof(StackPanel),
                ["DeskNoteBoard"] = typeof(StackPanel),
                ["TodoBoard"] = typeof(StackPanel),
                ["WebView"] = typeof(Microsoft.Web.WebView2.Wpf.WebView2),
                ["ClipboardBoard"] = typeof(StackPanel),
                ["ClipboardHistoryBoard"] = typeof(StackPanel),
                ["CheckInBoard"] = typeof(StackPanel),
                ["EmployeeBoard"] = typeof(WrapPanel),
                ["PluginHost"] = typeof(TextBlock),
                ["FriendBoard"] = typeof(StackPanel),
                ["AgentBoard"] = typeof(StackPanel),
                ["TimerBoard"] = typeof(StackPanel),
                ["CountdownBoard"] = typeof(StackPanel),
                ["FileAreaBoard"] = typeof(System.Windows.Controls.Grid),
                ["List"] = typeof(StackPanel),
                ["Badge"] = typeof(System.Windows.Controls.Border),
                ["CalendarGrid"] = typeof(StackPanel),
                ["FileDrop"] = typeof(System.Windows.Controls.Border),
                // #657 批 1/2 新增的六枚
                ["Markdown"] = typeof(FlowDocumentScrollViewer),
                ["Collapsible"] = typeof(Expander),
                ["TextBox"] = typeof(TextBox),
                ["CodeBlock"] = typeof(StackPanel),
                ["AnsiText"] = typeof(FlowDocumentScrollViewer),
                ["Diff"] = typeof(FlowDocumentScrollViewer),
                // #657 批 2 的后四枚（Select/Tree 无 repeat 时走「缺 source/as」的弱化分支，类型不变）
                ["ConfirmBar"] = typeof(System.Windows.Controls.Border),
                ["Image"] = typeof(System.Windows.Controls.Grid),
                ["Tree"] = typeof(StackPanel),
                ["Select"] = typeof(ComboBox)
            };
            // 与注册表逐字对齐 —— 新增节点若忘了补这里的期望类型，测试会先红
            Assert.Equal(expected.Keys.OrderBy(x => x, StringComparer.Ordinal),
                         Reg.Nodes.Keys.OrderBy(x => x, StringComparer.Ordinal));

            Sta(() =>
            {
                foreach (var (type, want) in expected)
                {
                    // SignalLightBoard 的 items 是类型直通绑定（List<SignalLightItem> 原对象，
                    // 条件组是结构化对象），夹具经数据源给真列表
                    var src2 = new FakeSource();
                    if (type == "SignalLightBoard")
                        src2.Values["sl.lights"] = new List<SideDesk.Models.SignalLightItem>
                        { new() { Color = "#FF0000", Size = 20, IsOn = true } };
                    if (type == "Carousel")
                        src2.Values["car.files"] = new List<string>();   // 空列表 → 空态提示
                    if (type == "PieChart")
                        src2.Values["st.slices"] = new List<PieSliceData>
                        { new(70, System.Windows.Media.Color.FromRgb(200, 60, 60)),
                          new(30, System.Windows.Media.Color.FromRgb(60, 120, 200)) };
                    if (type == "PomodoroTimer")
                        src2.Values["pm.snapshot"] = new SideDesk.Services.Modules.PomodoroSnapshot();
                    // 便签看板：notes 是类型直通绑定（List<StickyNote> 原对象），夹具给空列表 → 空板
                    if (type == "StickyBoard")
                        src2.Values["sn.notes"] = new List<SideDesk.Models.StickyNote>();
                    // 记事看板：notes 同为类型直通（List<DeskNote> 原对象），夹具给空列表 → 空板；
                    // editMode 是声明里的第二个槽位，须给值
                    if (type == "DeskNoteBoard")
                    {
                        src2.Values["dn.notes"] = new List<SideDesk.Models.DeskNote>();
                        src2.Values["dn.editMode"] = "false";
                    }
                    // 待办看板：items 同为类型直通（List<TodoItem> 原对象），夹具给空列表 → 空板
                    if (type == "TodoBoard")
                        src2.Values["td.items"] = new List<SideDesk.Models.TodoItem>();
                    // 内嵌网页：url 走绑定（文本槽位规则下 URL 的唯一合规形态）
                    if (type == "WebView")
                        src2.Values["wb.url"] = "https://example.invalid/";
                    // 剪贴板收藏：items 同为类型直通（List<ClipboardSavedItem> 原对象），夹具给空列表 → 空板
                    if (type == "ClipboardBoard")
                        src2.Values["cb.items"] = new List<SideDesk.Models.ClipboardSavedItem>();
                    // 剪贴板历史：items 是全局历史的快照（类型直通），夹具给空列表 → 空态提示
                    if (type == "ClipboardHistoryBoard")
                        src2.Values["ch.items"] = new List<SideDesk.Services.ClipboardEntry>();
                    // 打卡：items 类型直通（List<CheckInItem> 原对象），夹具给空列表 → 空网格
                    if (type == "CheckInBoard")
                        src2.Values["ci.items"] = new List<SideDesk.Models.CheckInItem>();
                    // 数字员工：items 类型直通（List<DigitalEmployee> 原对象），夹具给空列表 → 空网格
                    if (type == "EmployeeBoard")
                        src2.Values["emp.items"] = new List<SideDesk.Models.DigitalEmployee>();
                    // 插件宿主：夹具给空 id → 节点走「未指定插件」的弱化提示分支（TextBlock）
                    if (type == "PluginHost")
                        src2.Values["pl.pluginId"] = "";
                    // 好友列表：items 类型直通（List<FriendUser> 原对象），夹具给空列表 → 空态占位
                    if (type == "FriendBoard")
                        src2.Values["fr.items"] = new List<SideDesk.Services.FriendUser>();
                    // AGENT 会话：items 类型直通（List<AgentSession> 原对象），夹具给空列表 → 空态提示
                    if (type == "AgentBoard")
                        src2.Values["ag.items"] = new List<SideDesk.Services.AgentSession>();
                    // 计时器：items 类型直通（List<TimerItem> 原对象）→ 空列表；editMode 是声明里的第二个槽位，须给值
                    if (type == "TimerBoard")
                    {
                        src2.Values["tm.items"] = new List<SideDesk.Models.TimerItem>();
                        src2.Values["tm.editMode"] = "false";
                    }
                    // 倒计时：items 类型直通（List<CountdownItem> 原对象）→ 空列表；editMode 是第二个槽位，须给值
                    if (type == "CountdownBoard")
                    {
                        src2.Values["cd.items"] = new List<SideDesk.Models.CountdownItem>();
                        src2.Values["cd.editMode"] = "false";
                    }
                    // 文件区：items 类型直通（List<FileAreaItem> 原对象）→ 空列表（空态拖拽区）；另有布局/列数/编辑模式三个槽位
                    if (type == "FileAreaBoard")
                    {
                        src2.Values["fa.items"] = new List<SideDesk.Models.FileAreaItem>();
                        src2.Values["fa.layout"] = "List";
                        src2.Values["fa.columns"] = "1";
                        src2.Values["fa.editMode"] = "false";
                    }
                    var node = type switch
                    {
                        "Stack" or "Grid" or "Section" => Node(type, children: new List<UiNode> { Node("Text") }),
                        "Icon" => Node(type, props: new() { ["glyph"] = "A" }),
                        "SignalLightBoard" => Node(type, props: new() { ["items"] = "{sl.lights}" }),
                        "Carousel" => Node(type, props: new()
                        {
                            ["files"] = "{car.files}", ["height"] = "100",
                        }),
                        "RatioBar" => Node(type, props: new() { ["value"] = "42", ["color"] = "viz.appbar" }),
                        "PieChart" => Node(type, props: new() { ["slices"] = "{st.slices}", ["height"] = "100" }),
                        "PomodoroTimer" => Node(type, props: new() { ["snapshot"] = "{pm.snapshot}" }),
                        "StickyBoard" => Node(type, props: new() { ["notes"] = "{sn.notes}" }),
                        "DeskNoteBoard" => Node(type, props: new() { ["notes"] = "{dn.notes}", ["editMode"] = "{dn.editMode}" }),
                        "TodoBoard" => Node(type, props: new() { ["items"] = "{td.items}" }),
                        "WebView" => Node(type, props: new() { ["url"] = "{wb.url}" }),
                        "ClipboardBoard" => Node(type, props: new() { ["items"] = "{cb.items}" }),
                        "ClipboardHistoryBoard" => Node(type, props: new() { ["items"] = "{ch.items}" }),
                        "CheckInBoard" => Node(type, props: new() { ["items"] = "{ci.items}" }),
                        "EmployeeBoard" => Node(type, props: new() { ["items"] = "{emp.items}" }),
                        "PluginHost" => Node(type, props: new() { ["pluginId"] = "{pl.pluginId}" }),
                        "FriendBoard" => Node(type, props: new() { ["items"] = "{fr.items}" }),
                        "AgentBoard" => Node(type, props: new() { ["items"] = "{ag.items}" }),
                        "TimerBoard" => Node(type, props: new() { ["items"] = "{tm.items}", ["editMode"] = "{tm.editMode}" }),
                        "CountdownBoard" => Node(type, props: new() { ["items"] = "{cd.items}", ["editMode"] = "{cd.editMode}" }),
                        "FileAreaBoard" => Node(type, props: new()
                        {
                            ["items"] = "{fa.items}", ["layout"] = "{fa.layout}",
                            ["columnCount"] = "{fa.columns}", ["editMode"] = "{fa.editMode}"
                        }),
                        _ => Node(type)
                    };
                    var needsSource = type is "SignalLightBoard" or "Carousel" or "PieChart" or "PomodoroTimer" or "StickyBoard" or "TodoBoard" or "WebView" or "ClipboardBoard" or "ClipboardHistoryBoard" or "CheckInBoard" or "EmployeeBoard" or "PluginHost" or "FriendBoard" or "AgentBoard" or "TimerBoard" or "CountdownBoard" or "FileAreaBoard" or "DeskNoteBoard";
                    var view = UiRenderer.Build(Doc(node), Reg, needsSource ? src2 : null, null);
                    Assert.IsType(want, view.Element);
                }
            });
        }

        [Fact]
        public void 未知节点类型_抛出并点名_绝不静默跳过()
        {
            Sta(() =>
            {
                var ex = Assert.ThrowsAny<Exception>(() => UiRenderer.Build(Doc(Node("Wizard")), Reg, null, null));
                Assert.Contains("Wizard", ex.Message);
            });
        }

        // ---------- 绑定 ----------

        [Fact]
        public void 绑定首帧取值_且数据变化后重绘()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["m.cpu"] = "CPU 41%";
                var view = UiRenderer.Build(
                    Doc(Node("MetricCard", props: new() { ["text"] = "{m.cpu}" })), Reg, src, null);
                var btn = Assert.IsType<Button>(view.Element);
                Assert.Equal("CPU 41%", btn.Content);

                // 数据变了 → 重绘。这是迁移最容易漏的一环：首帧对了、之后不再更新
                src.Values["m.cpu"] = "CPU 92%";
                src.Raise();                       // 同一 STA 线程 ⇒ 同步重绘（真实应用里也是 UI 线程）
                Assert.Equal("CPU 92%", btn.Content);
            });
        }

        [Fact]
        public void 取不到绑定路径_渲染成空且不抛()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                var view = UiRenderer.Build(
                    Doc(Node("Text", props: new() { ["text"] = "{missing.path}" })), Reg, src, null);
                Assert.Equal("", Assert.IsType<TextBlock>(view.Element).Text);
            });
        }

        [Fact]
        public void bind槽位_Meter的value与max()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["m.pct"] = "73";
                src.Values["m.max"] = "100";
                var node = Node("Meter", props: new() { ["height"] = "8" },
                    bind: new() { ["value"] = "m.pct", ["max"] = "m.max" });
                var bar = Assert.IsType<ProgressBar>(UiRenderer.Build(Doc(node), Reg, src, null).Element);

                Assert.Equal(73d, bar.Value, 3);
                Assert.Equal(100d, bar.Maximum, 3);
                Assert.Equal(8d, bar.Height, 3);
            });
        }

        // ---------- 主题 token 不是硬编码值 ----------

        [Fact]
        public void 颜色走动态资源引用_而非硬编码画刷()
        {
            // ADR-0017 §4 的可执行版本：代码里不出现 "BrushTextMuted" 字面量，
            // 值来自 tokens.v1.json，落地形式是资源**引用**（随换肤生效）。
            Sta(() =>
            {
                var node = Node("Text", props: new() { ["text"] = "@common.add", ["color"] = "text.muted" });
                var tb = Assert.IsType<TextBlock>(UiRenderer.Build(Doc(node), Reg, null, null).Element);

                var local = tb.ReadLocalValue(TextBlock.ForegroundProperty);
                Assert.NotSame(DependencyProperty.UnsetValue, local);
                Assert.IsNotType<System.Windows.Media.SolidColorBrush>(local);
            });
        }

        [Fact]
        public void 字号走动态资源引用_而非硬编码数值()
        {
            Sta(() =>
            {
                var node = Node("Text", props: new() { ["text"] = "@common.add", ["size"] = "small" });
                var tb = Assert.IsType<TextBlock>(UiRenderer.Build(Doc(node), Reg, null, null).Element);

                var local = tb.ReadLocalValue(TextBlock.FontSizeProperty);
                Assert.NotSame(DependencyProperty.UnsetValue, local);
                Assert.IsNotType<double>(local);
            });
        }

        // ---------- Text 的 emoji 开关（issue #238 缺口一的首个补丁）----------

        [Fact]
        public void Text置emoji_换成彩色emoji文本控件_文本走它自己的依赖属性()
        {
            Sta(() =>
            {
                var node = Node("Text", props: new()
                {
                    ["text"] = "@common.add", ["emoji"] = "true", ["margin"] = "0,0,0,8",
                });
                var el = UiRenderer.Build(Doc(node), Reg, null, null).Element;

                // 精确类型 + 文本非空：Emoji.Wpf.TextBlock **遮蔽**了 TextBlock.Text，
                // 若把文本写进基类那个属性，它不会上屏 —— 这里的 Text 会是空串。这条就是那个坑的守门人。
                var tb = Assert.IsType<Emoji.Wpf.TextBlock>(el);
                Assert.Equal(SideDesk.Framework.Lang.T("common.add"), tb.Text);
                Assert.Equal(new Thickness(0, 0, 0, 8), tb.Margin);   // ApplyCommon 同样作用在它身上
            });
        }

        [Fact]
        public void Text置emoji_绑定首帧取值_且数据变化后重绘()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["t.text"] = "第一行";
                var node = Node("Text", props: new() { ["text"] = "{t.text}", ["emoji"] = "true" });
                var view = UiRenderer.Build(Doc(node), Reg, src, null);
                var tb = Assert.IsType<Emoji.Wpf.TextBlock>(view.Element);
                Assert.Equal("第一行", tb.Text);

                src.Values["t.text"] = "改过了";
                src.Raise();
                Assert.Equal("改过了", tb.Text);   // 重求值也必须落到遮蔽后的那个 Text 属性上
            });
        }

        [Fact]
        public void Text不写emoji_仍是普通TextBlock()
        {
            Sta(() =>
            {
                var node = Node("Text", props: new() { ["text"] = "@common.add" });
                var el = UiRenderer.Build(Doc(node), Reg, null, null).Element;

                Assert.IsType<TextBlock>(el);                    // 精确类型：已验收卡片走的路一条没变
                Assert.IsNotType<Emoji.Wpf.TextBlock>(el);
            });
        }

        // ---------- Box 与版面词汇（P2 加）----------

        [Fact]
        public void Box_带外观的容器_单子节点直接成Child()
        {
            Sta(() =>
            {
                var host = new Grid
                {
                    Resources = new ResourceDictionary
                    {
                        ["CornerRadiusSmall"] = new CornerRadius(4),
                        ["BrushAccent"] = new SolidColorBrush(Color.FromRgb(1, 2, 3)),
                    }
                };
                var node = Node("Box",
                    props: new()
                    {
                        ["width"] = "64", ["height"] = "64", ["radius"] = "small",
                        ["color"] = "accent", ["borderWidth"] = "1.5",
                        ["align"] = "center", ["opacity"] = "0.4", ["margin"] = "0,0,0,8",
                    },
                    children: new List<UiNode> { Node("Text", props: new() { ["text"] = "@common.add" }) });
                var box = Assert.IsType<System.Windows.Controls.Border>(
                    UiRenderer.Build(Doc(node), Reg, null, null).Element);

                Assert.Equal(64d, box.Width, 3);
                Assert.Equal(64d, box.Height, 3);
                Assert.Equal(0.4d, box.Opacity, 3);
                Assert.Equal(new Thickness(0, 0, 0, 8), box.Margin);
                Assert.Equal(HorizontalAlignment.Center, box.HorizontalAlignment);
                Assert.Equal(1.5d, box.BorderThickness.Left, 3);
                Assert.IsType<TextBlock>(box.Child);      // 单子节点直接成 Child

                // 圆角/底色走资源引用（不是硬编码）
                Assert.NotSame(DependencyProperty.UnsetValue,
                               box.ReadLocalValue(System.Windows.Controls.Border.CornerRadiusProperty));
                Assert.IsNotType<SolidColorBrush>(
                               box.ReadLocalValue(System.Windows.Controls.Border.BackgroundProperty));
            });
        }

        [Fact]
        public void Box_多子节点时包一层()
        {
            Sta(() =>
            {
                var node = Node("Box", children: new List<UiNode>
                {
                    Node("Text", props: new() { ["text"] = "@common.add" }),
                    Node("Text", props: new() { ["text"] = "@common.add" }),
                });
                var box = Assert.IsType<System.Windows.Controls.Border>(
                    UiRenderer.Build(Doc(node), Reg, null, null).Element);
                Assert.IsType<StackPanel>(box.Child);
            });
        }

        [Fact]
        public void Grid_混合列宽_按段建ColumnDefinitions()
        {
            Sta(() =>
            {
                var node = Node("Grid",
                    props: new() { ["columns"] = "52,auto,*" },
                    children: new List<UiNode>
                    {
                        Node("Text", props: new() { ["text"] = "@common.add" }),
                        Node("Text", props: new() { ["text"] = "@common.add" }),
                        Node("Text", props: new() { ["text"] = "@common.add" }),
                    });
                var grid = Assert.IsType<Grid>(UiRenderer.Build(Doc(node), Reg, null, null).Element);

                Assert.Equal(3, grid.ColumnDefinitions.Count);
                Assert.Equal(52d, grid.ColumnDefinitions[0].Width.Value, 3);
                Assert.Equal(GridUnitType.Auto, grid.ColumnDefinitions[1].Width.GridUnitType);
                Assert.Equal(GridUnitType.Star, grid.ColumnDefinitions[2].Width.GridUnitType);
                Assert.Equal(3, grid.Children.Count);
                Assert.Equal(2, Grid.GetColumn((UIElement)grid.Children[2]));
            });
        }

        [Fact]
        public void Grid_单个数字仍走等宽()
        {
            Sta(() =>
            {
                var node = Node("Grid", props: new() { ["columns"] = "7" });
                Assert.IsType<System.Windows.Controls.Primitives.UniformGrid>(
                    UiRenderer.Build(Doc(node), Reg, null, null).Element);
            });
        }

        [Fact]
        public void Text_粗细与对齐与边距()
        {
            Sta(() =>
            {
                var node = Node("Text", props: new()
                {
                    ["text"] = "@common.add", ["weight"] = "semibold",
                    ["align"] = "center", ["alignV"] = "center", ["margin"] = "0,0,0,8",
                });
                var tb = Assert.IsType<TextBlock>(UiRenderer.Build(Doc(node), Reg, null, null).Element);
                Assert.Equal(FontWeights.SemiBold, tb.FontWeight);
                Assert.Equal(HorizontalAlignment.Center, tb.HorizontalAlignment);
                Assert.Equal(VerticalAlignment.Center, tb.VerticalAlignment);
                Assert.Equal(new Thickness(0, 0, 0, 8), tb.Margin);
            });
        }

        // ---------- Repeat（P2 加：集合展开）----------

        private static UiNode DayTemplate() => Node("Text",
            props: new() { ["text"] = "{day.label}", ["color"] = "{day.level}" });

        [Fact]
        public void Repeat_按集合展开_子节点逐项取值()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Items["days"] = new List<IUiDataSource>
                {
                    new ItemSource(new() { ["label"] = "周一 1h", ["level"] = "text.muted" }, new Counter()),
                    new ItemSource(new() { ["label"] = "今天 3h", ["level"] = "accent" }, new Counter()),
                };
                var node = Node("Repeat",
                    props: new() { ["spacing"] = "4" },
                    children: new List<UiNode> { DayTemplate() });
                node = node with { RepeatSource = "days", RepeatAs = "day" };

                var panel = Assert.IsType<StackPanel>(UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Equal(2, panel.Children.Count);
                Assert.Equal("周一 1h", ((TextBlock)panel.Children[0]).Text);
                Assert.Equal("今天 3h", ((TextBlock)panel.Children[1]).Text);
            });
        }

        // ---------- Repeat 方形铺排（issue 165：月度热力图格子随卡宽收缩）----------

        private static UiNode CellTemplate() => Node("Box",
            props: new() { ["color"] = "{cell.color}", ["margin"] = "2" });

        private static UiNode SquareCellsNode() => Node("Repeat", props: new()
        {
            ["columns"] = "3", ["squareCells"] = "true", ["cellCap"] = "30",
        }, children: new List<UiNode> { CellTemplate() });

        [Fact]
        public void Repeat_方形铺排_内容边长取列距与上限的小者()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Items["cells"] = new List<IUiDataSource>
                {
                    new ItemSource(new() { ["color"] = "accent" }, new Counter()),
                    new ItemSource(new() { ["color"] = "text.muted" }, new Counter()),
                    new ItemSource(new() { ["color"] = "text.main" }, new Counter()),
                };
                var node = SquareCellsNode() with { RepeatSource = "cells", RepeatAs = "cell" };

                var grid = Assert.IsType<SquareUniformGrid>(
                    UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Equal(3, grid.Columns);

                // 宽 150：列距 50 > 上限 30 → 内容 30，Box 拉伸填到 30 − 2×2 = 26（旧 MaxCell 语义）
                grid.Measure(new Size(150, double.PositiveInfinity));
                Assert.Equal(30, grid.DesiredSize.Height);          // 行距 = 内容边长（封顶时不随列距变大）
                grid.Arrange(new Rect(0, 0, 150, grid.DesiredSize.Height));
                var border = Assert.IsType<System.Windows.Controls.Border>(grid.Children[0]);
                Assert.Equal(26, border.ActualWidth);
                Assert.Equal(26, border.ActualHeight);

                // 宽 60：列距 20 < 上限 → 内容 20，Box = 16（窄卡随宽收缩，不再固定 26 重叠）
                grid.Measure(new Size(60, double.PositiveInfinity));
                grid.Arrange(new Rect(0, 0, 60, grid.DesiredSize.Height));
                Assert.Equal(16, border.ActualWidth);
                Assert.Equal(16, border.ActualHeight);
            });
        }

        [Fact]
        public void Repeat_方形铺排_缺columns退线性_未开启时仍是UniformGrid()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Items["cells"] = Array.Empty<IUiDataSource>();

                var linear = SquareCellsNode();
                linear = linear with
                {
                    RepeatSource = "cells", RepeatAs = "cell",
                    Props = new Dictionary<string, string> { ["squareCells"] = "true" },
                };
                Assert.IsType<StackPanel>(UiRenderer.Build(Doc(linear), Reg, src, null).Element);

                var stock = SquareCellsNode() with { RepeatSource = "cells", RepeatAs = "cell" };
                stock = stock with
                {
                    Props = new Dictionary<string, string> { ["columns"] = "7" },
                };
                Assert.IsType<System.Windows.Controls.Primitives.UniformGrid>(
                    UiRenderer.Build(Doc(stock), Reg, src, null).Element);
            });
        }

        [Fact]
        public void Repeat_绑定列数_首渲染即换装()
        {
            // 旧实现潜伏缺陷：首渲染时容器还是 StackPanel，换装条件永假 → 第一帧按线性渲染
            // （数据看板首帧少列，要等一次数据变更才恢复）。
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["d.columns"] = "3";
                src.Items["cells"] = new List<IUiDataSource>
                {
                    new ItemSource(new() { ["color"] = "accent" }, new Counter()),
                    new ItemSource(new() { ["color"] = "text.muted" }, new Counter()),
                    new ItemSource(new() { ["color"] = "text.main" }, new Counter()),
                };
                var node = Node("Repeat", props: new() { ["columns"] = "{d.columns}" },
                    children: new List<UiNode> { CellTemplate() });
                node = node with { RepeatSource = "cells", RepeatAs = "cell" };

                var grid = Assert.IsType<System.Windows.Controls.Primitives.UniformGrid>(
                    UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Equal(3, grid.Columns);
                Assert.Equal(3, grid.Children.Count);
            });
        }

        [Fact]
        public void Repeat_绑定列数_按数据源铺成等宽网格()
        {
            // 回归：RenderRepeat 曾把 columns 经 StructuralProp 读取，绑定被吃掉（刷"结构性属性
            // 不支持绑定"日志 + 永远单列 StackPanel），数据看板的"列数 1-4"设置静默失效。
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["d.columns"] = "2";
                src.Items["items"] = new List<IUiDataSource>
                {
                    new ItemSource(new() { ["label"] = "甲" }, new Counter()),
                    new ItemSource(new() { ["label"] = "乙" }, new Counter()),
                };
                var node = Node("Repeat", props: new() { ["columns"] = "{d.columns}" },
                    children: new List<UiNode> { Node("Text", props: new() { ["text"] = "{it.label}" }) });
                node = node with { RepeatSource = "items", RepeatAs = "it" };

                var grid = Assert.IsType<System.Windows.Controls.Primitives.UniformGrid>(
                    UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Equal(2, grid.Columns);
                Assert.Equal(2, grid.Children.Count);
            });
        }

        [Fact]
        public void Box_边框绑定空串_静默跳过不设值()
        {
            // 回归：数据源有意给的空值（每日活跃非今天格子无边框）曾掉进用户值回落，
            // BrushConverter 解析空串抛 FormatException（首查异常噪音）+ 每格刷一条 DEBUG 日志。
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["cell.border"] = "";
                var node = Node("Box", props: new() { ["border"] = "{cell.border}" },
                    children: new List<UiNode> { Node("Text", props: new() { ["text"] = "@common.add" }) });

                var box = Assert.IsType<System.Windows.Controls.Border>(
                    UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Equal(DependencyProperty.UnsetValue,
                             box.ReadLocalValue(System.Windows.Controls.Border.BorderBrushProperty));
            });
        }

        [Fact]
        public void Repeat_集合变化后重建_且重求值动作不积压()
        {
            // **怎么证明"不积压"**：用一个**跨所有项共享**的计数器数取值次数。
            // 若旧子树的重求值动作没被清掉，它们会继续跑（指向已丢弃的元素），
            // 症状是"一次 Raise 引发的**总**取值次数随重建次数线性增长"。
            //
            // 这一条我写错过两版，都靠阳性对照（临时去掉剪枝）才发现是空的：
            // 第一版只数"当前那一项"的取值 —— 而过期动作指向的是**旧项**，根本量不到；
            // 第二版连"真的重建了"都没断言。现在断言的是**总数不随重建次数增长**。
            Sta(() =>
            {
                var counter = new Counter();
                var src = new FakeSource();
                src.Items["days"] = Days(counter, 1);

                var node = (Node("Repeat", children: new List<UiNode> { DayTemplate() }))
                    with { RepeatSource = "days", RepeatAs = "day" };
                var panel = Assert.IsType<StackPanel>(UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Single(panel.Children);

                int? delta1 = null;
                for (var round = 0; round < 3; round++)
                {
                    src.Items["days"] = Days(counter, 2);
                    var before = counter.N;
                    src.Raise();
                    var delta = counter.N - before;

                    Assert.Equal(2, panel.Children.Count);       // 真的重建了
                    Assert.True(delta > 0, "一次 Raise 没引发任何取值");
                    delta1 ??= delta;
                    Assert.Equal(delta1.Value, delta);           // **不随重建次数增长**
                }
            });
        }

        private static List<IUiDataSource> Days(Counter c, int n)
        {
            var list = new List<IUiDataSource>();
            for (var i = 0; i < n; i++)
                list.Add(new ItemSource(new() { ["label"] = $"d{i}", ["level"] = "accent" }, c));
            return list;
        }

        [Fact]
        public void Repeat_集合取不到_渲染成空且不抛()
        {
            Sta(() =>
            {
                var src = new FakeSource();   // 没登记任何集合
                var node = (Node("Repeat", children: new List<UiNode> { DayTemplate() }))
                    with { RepeatSource = "missing", RepeatAs = "day" };
                var panel = Assert.IsType<StackPanel>(UiRenderer.Build(Doc(node), Reg, src, null).Element);
                Assert.Empty(panel.Children);
            });
        }

        [Fact]
        public void Repeat_模板有多个子节点时_每项包一层()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Items["rows"] = new List<IUiDataSource>
                { new ItemSource(new() { ["label"] = "a" }, new Counter()) };
                var node = (Node("Repeat", children: new List<UiNode>
                {
                    Node("Text", props: new() { ["text"] = "{row.label}" }),
                    Node("Text", props: new() { ["text"] = "★" }),
                })) with { RepeatSource = "rows", RepeatAs = "row" };

                var panel = Assert.IsType<StackPanel>(UiRenderer.Build(Doc(node), Reg, src, null).Element);
                var item = Assert.IsType<StackPanel>(panel.Children[0]);   // 每项一个元素
                Assert.Equal(2, item.Children.Count);
            });
        }

        // ---------- token 槽位可绑定（P2 加：语义名由数据给）----------

        [Fact]
        public void 颜色槽位可绑定_语义名由数据给_且数据变化后跟变()
        {
            // 为什么需要：每日活跃的行色、日历格子的深浅、看板条目色都是"数据算出来的"，
            // 而计算归数据源（ADR-0017 §1：YAML 不做运算）—— 所以数据源返回**语义名**，
            // 渲染器查表。校验器早就允许（CheckToken 对绑定直接放行），缺的只是渲染器这一侧。
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["theme.fg"] = "text.muted";

                var muted = new SolidColorBrush(Color.FromRgb(1, 2, 3));
                var accent = new SolidColorBrush(Color.FromRgb(4, 5, 6));
                var host = new Grid
                {
                    Resources = new ResourceDictionary
                    {
                        ["BrushTextMuted"] = muted,
                        ["BrushAccent"] = accent,
                    }
                };

                var view = UiRenderer.Build(
                    Doc(Node("Text", props: new() { ["text"] = "@common.add", ["color"] = "{theme.fg}" })),
                    Reg, src, null);
                host.Children.Add(view.Element);
                host.Measure(new Size(200, double.PositiveInfinity));
                host.Arrange(new Rect(0, 0, 200, 20));
                host.UpdateLayout();

                var tb = Assert.IsType<TextBlock>(view.Element);
                Assert.Equal(muted.Color, ((SolidColorBrush)tb.Foreground).Color);   // 解析到真资源，不是硬编码

                src.Values["theme.fg"] = "accent";
                src.Raise();
                Assert.Equal(accent.Color, ((SolidColorBrush)tb.Foreground).Color);  // 数据变了要跟变
            });
        }

        [Fact]
        public void 字号槽位也可绑定()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["font.key"] = "small";
                var host = new Grid
                {
                    Resources = new ResourceDictionary { ["FontSizeSmall"] = 11d }
                };
                var view = UiRenderer.Build(
                    Doc(Node("Text", props: new() { ["text"] = "@common.add", ["size"] = "{font.key}" })),
                    Reg, src, null);
                host.Children.Add(view.Element);
                host.Measure(new Size(200, double.PositiveInfinity));
                host.Arrange(new Rect(0, 0, 200, 20));
                host.UpdateLayout();

                Assert.Equal(11d, Assert.IsType<TextBlock>(view.Element).FontSize, 3);
            });
        }

        [Fact]
        public void 颜色槽位绑到不存在的语义名_不抛且不设色()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["theme.fg"] = "no.such.token";
                var view = UiRenderer.Build(
                    Doc(Node("Text", props: new() { ["text"] = "@common.add", ["color"] = "{theme.fg}" })),
                    Reg, src, null);
                Assert.IsType<TextBlock>(view.Element);   // 不抛
            });
        }



        [Fact]
        public void 点击派发动作名()
        {
            Sta(() =>
            {
                var invoked = new List<string>();
                var host = new DelegateUiActionHost(a => { invoked.Add(a); return true; });
                var node = Node("Button", props: new() { ["label"] = "@common.add" },
                    events: new() { ["click"] = "usage-stats.open" });
                var btn = Assert.IsType<Button>(UiRenderer.Build(Doc(node), Reg, null, host).Element);

                btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(new[] { "usage-stats.open" }, invoked);
            });
        }

        // ---------- 两张试点卡的真实声明 ----------

        [Theory]
        [InlineData("system-monitor")]
        [InlineData("usage-stats")]
        [InlineData("daily-activity-today")]
        [InlineData("daily-activity-week")]
        [InlineData("daily-activity-month")]
        [InlineData("screen-time-list")]
        [InlineData("screen-time-pie")]
        [InlineData("screen-time-category")]
        [InlineData("screen-time-window")]
        [InlineData("ai-chat")]
        [InlineData("sticky-notes")]
        [InlineData("todo")]
        [InlineData("web-baidu")]
        [InlineData("clipboard")]
        [InlineData("clipboard-history")]
        [InlineData("checkin")]
        [InlineData("employees")]
        [InlineData("plugin")]
        [InlineData("friend")]
        [InlineData("timer")]
        [InlineData("countdown")]
        [InlineData("file-area")]
        public void 每张已落盘的卡片声明_都能通过校验(string cardId)
        {
            // 只验**声明**（校验器的契约），不渲染 —— 渲染那一步对每日活跃需要实时数据，
            // 归 Windows 侧的验收工具管（tools/ui-render-harness）。
            var doc = UiCardHost.LoadCard(cardId, out var reason);
            Assert.True(doc != null, $"卡片 {cardId} 的声明没通过校验：{reason}");
        }

        [Theory]
        [InlineData("system-monitor")]
        [InlineData("usage-stats")]
        public void 试点卡的真实声明_能通过校验并渲染(string cardId)
        {
            Sta(() =>
            {
                var src = new FakeSource();
                foreach (var p in SideDesk.UI.Yaml.Cards.SystemMetricsSource.Paths) src.Values[p] = "x";
                var view = UiCardHost.Build(cardId, src, new DelegateUiActionHost(_ => true), out _);
                Assert.NotNull(view);
                Assert.NotNull(view!.Element);
            });
        }

        [Fact]
        public void 系统监控卡_三块指标卡_且标题取自声明()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["metrics.cpuText"] = "CPU";
                var view = UiCardHost.Build("system-monitor", src, new DelegateUiActionHost(_ => true), out _)!;

                var panel = Assert.IsType<StackPanel>(view.Element);
                Assert.Equal(3, panel.Children.Count);
                foreach (UIElement child in panel.Children) Assert.IsType<Button>(child);

                // 标题槽位 @nativePanel.systemInfo → 走 Lang.T，不是把键原样显示
                var title = UiCardHost.ResolveTitle(view.Document, src);
                Assert.False(title.StartsWith("@"), $"标题没有被解析成文案，拿到的是 '{title}'");
                Assert.NotEqual("", title);
            });
        }

        [Fact]
        public void 使用统计卡_两个按钮_动作名带模块前缀()
        {
            Sta(() =>
            {
                var view = UiCardHost.Build("usage-stats", null, new DelegateUiActionHost(_ => true), out _)!;
                var panel = Assert.IsType<StackPanel>(view.Element);
                Assert.Equal(2, panel.Children.Count);

                var actions = UiDocumentLoader.Walk(view.Document.Root)
                    .SelectMany(n => n.Events.Values).ToList();
                Assert.Equal(2, actions.Count);
                foreach (var a in actions) Assert.StartsWith("usage-stats.", a);
            });
        }

        /// <summary>
        /// AI 对话卡（[UI-2] #72 Stage 4e 首批）：旧的 <c>BuildAIChatWidget</c> 手搓一个 Button 交给 WrapWidget，
        /// 现在由 <c>ai-chat.yaml</c> 声明。这里钉住三件事：① 根节点就是那个按钮（不额外包容器，与原 DOM 一致）；
        /// ② 文案与标题槽位走 Lang.T，不是把键原样显示；③ 点击真的派发到宿主动作名 —— 宿主侧
        /// <c>InvokeCardAction</c> 的 <c>ai-chat.open</c> 分支据此接线，动作名拼错时这条会红。
        /// </summary>
        [Fact]
        public void AI对话卡_一个按钮_点击派发到宿主动作名()
        {
            Sta(() =>
            {
                var invoked = new List<string>();
                var view = UiCardHost.Build("ai-chat", null,
                    new DelegateUiActionHost(a => { invoked.Add(a); return true; }), out _);
                Assert.NotNull(view);

                var btn = Assert.IsType<Button>(view!.Element);
                Assert.Equal(SideDesk.Framework.Lang.T("nativePanel.openAiChat"), btn.Content);
                Assert.Equal(SideDesk.Framework.Lang.T("nativePanel.aiChat"),
                    UiCardHost.ResolveTitle(view.Document, null));

                // 动作名带卡片前缀（与 usage-stats.* 同形，ADR-0019 §4 的同名规则）
                var actions = UiDocumentLoader.Walk(view.Document.Root)
                    .SelectMany(n => n.Events.Values).ToList();
                Assert.Equal(new[] { "ai-chat.open" }, actions);

                // 未注册的动作名渲染器只记日志不派发 —— 这里给的是注册好的宿主，点击必须送达
                btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(new[] { "ai-chat.open" }, invoked);
            });
        }

        /// <summary>
        /// 回归（issue #183）：番茄钟卡的两个条件按钮（<c>if: "{pm.failed}"</c> 重试钮 /
        /// <c>if: "{pm.ready}"</c> 开始暂停钮）必须真的渲染。UiRenderer 对 if 的求值是构建时的
        /// 字符串 "true"（Ordinal）比对——数据源若给裸 bool（ToString() = "True"）条件节点会被整棵
        /// 丢弃，按钮永不可见（自 P3 起一直如此）。这里喂**真** PomodoroSource、走**真** pomodoro.yaml，
        /// 钉住"按钮确实在"——这正是偏离源头字符串化约定时唯一会红的测试。
        /// </summary>
        [Fact]
        public void 番茄钟卡_条件按钮随连接态出现()
        {
            Sta(() =>
            {
                var svc = new SideDesk.Services.Modules.PomodoroModuleService(
                    new SideDesk.Models.PomodoroSettings());
                var src = new SideDesk.UI.Yaml.Cards.PomodoroSource(svc);
                var actions = new DelegateUiActionHost(_ => true);

                // 结构：Box > Stack[ 模式菜单按钮, PomodoroTimer, (if pm.failed 重试钮), (if pm.ready 开始暂停钮), 状态行 ]
                static StackPanel StackOf(UiCardView v) =>
                    Assert.IsType<StackPanel>(Assert.IsType<Border>(v.Element).Child);

                // ① 未就绪、无失败：只有模式菜单按钮（基线 3 = 按钮 + 计时器 + 状态行）
                var a = UiCardHost.Build("pomodoro", src, actions, out var reason);
                Assert.True(a != null, $"番茄钟卡构建失败：{reason}");
                Assert.Equal(3, StackOf(a!).Children.Count);

                // ② Ready：开始/暂停钮（if pm.ready）出现 —— 修复前这里恒为 3
                svc.Snapshot.Ready = true;
                var sb = StackOf(UiCardHost.Build("pomodoro", src, actions, out _)!);
                Assert.Equal(4, sb.Children.Count);
                Assert.IsType<Button>(sb.Children[2]);

                // ③ 失败：重试钮（if pm.failed）出现且为禁用态
                svc.Snapshot.Ready = false;
                svc.Snapshot.Failure = "SidecarSpawnFailed: 模块产物缺失";
                var sc = StackOf(UiCardHost.Build("pomodoro", src, actions, out _)!);
                Assert.Equal(4, sc.Children.Count);
                Assert.False(Assert.IsType<Button>(sc.Children[2]).IsEnabled);
            });
        }

        [Theory]
        [InlineData("en", "en-US")]
        [InlineData("zh-CN", "zh-CN")]
        public void 月度标题_i18n日期契约_不得再出现字面MMMM(string dict, string culture)
        {
            // 回归（2026-09-29 修）：sym69ad/sym1613 的词典值曾写 {1:MMMM}（期望 DateTime），
            // 调用点却传 int 月份 —— .NET 对 int 不认 MMMM 就**原样打印**，九种语言的
            // 月标题显示过 "MMMM 2026"。契约已统一为"传当月 1 号的 DateTime"。
            //
            // ⚠️ **不经过 Lang.T**（第一版为此在 CI 的 en-US runner 上红过）：
            // Lang 未 Init 时按 CurrentUICulture.Name 拼词典文件名，"en-US" 找不到
            // langs/en-US.json → 空词典 → T() 回退返回键名 → 断言建立在不存在的翻译上。
            // 这是 runner 替我们抓到的环境依赖 —— 测试改为**纯数据驱动**：直接读仓库词典
            // 文件 + string.Format，与运行环境无关。（这个发现也记录在此：任何"没 Init
            // 就调 Lang.T"的路径，在文化名与词典文件名不一致的环境下都会静默拿到键名。）
            var dir = RepoRoot();
            var path = Path.Combine(dir, "src", "SideDesk", "langs", dict + ".json");
            Assert.True(File.Exists(path), $"词典不存在：{path}");
            var d = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
            var v69 = (string?)d["nativePanel.sym69ad"];
            var v16 = (string?)d["nativePanel.sym1613"];
            Assert.False(string.IsNullOrEmpty(v69) || string.IsNullOrEmpty(v16));

            var month = new DateTime(2026, 9, 1);
            var cultureInfo = System.Globalization.CultureInfo.GetCultureInfo(culture);
            var out69 = string.Format(cultureInfo, v69!, month);
            var out16 = string.Format(cultureInfo, v16!, month, "周二");

            // 契约本体：DateTime 进去，月名按文化出，绝无字面 MMMM
            Assert.DoesNotContain("MMMM", out69);
            Assert.DoesNotContain("MMMM", out16);
            Assert.Contains("2026", out69);
            Assert.Contains("2026", out16);
            Assert.Contains("周二", out16);
        }

        [Fact]
        public void 轮播节点_翻页与自动播放()
        {
            Sta(() =>
            {
                var src = new FakeSource();
                src.Values["car.files"] = new List<string> { "a.png", "b.png", "c.png" };
                var node = Node("Carousel", props: new()
                {
                    ["files"] = "{car.files}", ["height"] = "100",
                    ["intervalSeconds"] = "1", ["autoPlay"] = "true",
                });
                var grid = Assert.IsType<Grid>(
                    UiRenderer.Build(Doc(node), Reg, src, null).Element);
                var board = (CarouselNode)grid.Tag;

                // 空态隐藏、序号显示（首帧 a.png）
                var empty = grid.Children.OfType<TextBlock>().First(t => t.Text == Framework.Lang.T("nativePanel.carouselNoFolderHint"));
                Assert.Equal(Visibility.Collapsed, empty.Visibility);

                board.Next();
                board.Prev();
                board.Prev();   // 0 -> 回绕到末尾
                // 自动播放已启动且可停
                Assert.True(board.IsPlaying);
                board.StopAutoPlay();
                Assert.False(board.IsPlaying);
            });
        }

        [Fact]
        public void 声明缺失_返回null并给出原因()
        {
            Sta(() =>
            {
                var view = UiCardHost.Build("no-such-card", null, null, out var reason);
                Assert.Null(view);
                Assert.False(string.IsNullOrEmpty(reason));
            });
        }
    }
}
