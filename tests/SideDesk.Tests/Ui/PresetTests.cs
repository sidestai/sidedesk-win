using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 布局预设（ADR-0022 §3）：listRow 的载入期骨架校验、权威道规则、渲染展开。
/// </summary>
public class PresetTests : IDisposable
{
    private static readonly UiRegistries Reg =
        UiRegistries.Load(Path.Combine(AppContext.BaseDirectory, "resources", "ui"));

    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    /// <summary>临时目录夹具：拷真实 nodes/tokens，写一份可定制的 presets.v1.json。</summary>
    private sealed class TempDir : IDisposable
    {
        public string Path { get; } =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sd-presets-" + Guid.NewGuid().ToString("N"));
        public TempDir()
        {
            Directory.CreateDirectory(Path);
            foreach (var f in new[] { "nodes.v1.json", "tokens.v1.json" })
                File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, "resources", "ui", f),
                          System.IO.Path.Combine(Path, f));
        }
        public void WritePresets(string json) =>
            File.WriteAllText(System.IO.Path.Combine(Path, "presets.v1.json"), json);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    // ---------- 数据面 ----------

    [Fact]
    public void listRow载入_参数与骨架形状()
    {
        var p = Assert.Single(Reg.Presets.Values);
        Assert.Equal("listRow", p.Name);
        Assert.Equal(3, p.Params.Count);
        Assert.Equal("Grid", p.Skeleton.Type);
        Assert.Equal(2, p.Skeleton.Children.Count);
        Assert.All(p.Skeleton.Children, c => Assert.Equal("Text", c.Type));
    }

    [Fact]
    public void 骨架违约_载入即抛_不静默()
    {
        _tmp.WritePresets("""
            {
              "schema": "ui/presets/v1",
              "defaults": {},
              "styles": {},
              "presets": {
                "bad": {
                  "params": {},
                  "expand": {
                    "type": "Grid",
                    "props": { "columns": "*,auto" },
                    "children": [
                      { "type": "Text", "props": { "text": "{nope}" } }
                    ]
                  }
                }
              }
            }
            """);
        var ex = Assert.Throws<InvalidOperationException>(() => UiRegistries.Load(_tmp.Path));
        Assert.Contains("占位符", ex.Message);   // {nope} 引用未声明参数
    }

    // ---------- 权威道 ----------

    private static string[] Validate(string yaml) =>
        UiDocumentValidator.Validate(yaml, Reg, "fixture").ToArray();

    private const string DocHead = """
        schema: sideui/v1
        id: t
        title: "@nativePanel.pomodoro"
        category: data
        body:
        """;

    [Fact]
    public void 合法preset文档_零错误()
    {
        var errs = Validate($$"""
            {{DocHead}}
              type: Stack
              children:
                - preset: listRow
                  props:
                    label: "{app.name}"
                    value: "{app.duration}"
                    valueColor: viz.duration
            """);
        Assert.Empty(errs);
    }

    [Fact]
    public void 未知预设_拒绝()
    {
        var errs = Validate($$"""
            {{DocHead}}
              type: Stack
              children:
                - preset: gridRow
                  props:
                    label: "{app.name}"
            """);
        Assert.Contains(errs, e => e.Contains("未知预设 'gridRow'"));
    }

    [Fact]
    public void preset与type同给_拒绝()
    {
        var errs = Validate($$"""
            {{DocHead}}
              type: Stack
              children:
                - type: Grid
                  preset: listRow
                  props:
                    label: "{app.name}"
            """);
        Assert.Contains(errs, e => e.Contains("preset 与 type 同给"));
    }

    [Fact]
    public void 未声明参数_拒绝()
    {
        var errs = Validate($$"""
            {{DocHead}}
              type: Stack
              children:
                - preset: listRow
                  props:
                    label: "{app.name}"
                    ratio: "{app.ratio}"
            """);
        Assert.Contains(errs, e => e.Contains("不支持参数 'ratio'"));
    }

    [Fact]
    public void 参数kind违约_拒绝()
    {
        var errs = Validate($$"""
            {{DocHead}}
              type: Stack
              children:
                - preset: listRow
                  props:
                    label: "{app.name}"
                    value: "{app.duration}"
                    valueColor: 14
            """);
        Assert.Contains(errs, e => e.Contains("valueColor"));
    }

    [Fact]
    public void preset带children_拒绝()
    {
        var errs = Validate($$"""
            {{DocHead}}
              type: Stack
              children:
                - preset: listRow
                  props:
                    label: "{app.name}"
                  children:
                    - type: Text
                      props:
                        text: "@nativePanel.cpu"
            """);
        Assert.Contains(errs, e => e.Contains("预设节点只允许 preset/props"));
    }

    // ---------- 渲染展开 ----------

    private sealed class Src : SideDesk.UI.Yaml.IUiDataSource
    {
        public readonly Dictionary<string, object?> Values = new(StringComparer.Ordinal);
        public event Action? Changed { add { } remove { } }
        public bool TryGet(string path, out object? value) => Values.TryGetValue(path, out value);
    }

    private static void Sta(Action a)
    {
        Exception? error = null;
        var t = new System.Threading.Thread(() =>
        {
            try { a(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(System.Threading.ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw error;
    }

    [Fact]
    public void 展开_Grid加两Text_参数经绑定取值()
    {
        Sta(() =>
        {
            var src = new Src { Values = { ["app.name"] = "chrome", ["app.duration"] = "1h 2m" } };
            var root = new UiNode("Preset",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["preset"] = "listRow",
                    ["label"] = "{app.name}",
                    ["value"] = "{app.duration}",
                    ["valueColor"] = "viz.duration",
                },
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                new List<UiNode>(), null);
            var view = UiRenderer.Build(new UiDocument
            {
                Id = "test", Title = "@common.add", Root = root, Source = "test",
            }, Reg, src, null);

            // Grid 带 columns 混合宽度时渲染为 Grid（UniformGrid 只用于等宽列特例）
            var grid = Assert.IsType<System.Windows.Controls.Grid>(view.Element);
            Assert.Equal(2, grid.Children.Count);
            var l = Assert.IsType<System.Windows.Controls.TextBlock>(grid.Children[0]);
            var v = Assert.IsType<System.Windows.Controls.TextBlock>(grid.Children[1]);
            Assert.Equal("chrome", l.Text);
            Assert.Equal("1h 2m", v.Text);
        });
    }

    [Fact]
    public void 可选参数缺省_丢弃prop_照常渲染()
    {
        Sta(() =>
        {
            var src = new Src { Values = { ["app.name"] = "x", ["app.duration"] = "1s" } };
            var root = new UiNode("Preset",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["preset"] = "listRow",
                    ["label"] = "{app.name}",
                    ["value"] = "{app.duration}",
                    // valueColor 省略 → 骨架里 color prop 整个丢弃 → 走 Text 默认色
                },
                new Dictionary<string, string>(), new Dictionary<string, string>(),
                new List<UiNode>(), null);
            var view = UiRenderer.Build(new UiDocument
            {
                Id = "test", Title = "@common.add", Root = root, Source = "test",
            }, Reg, src, null);
            Assert.IsType<System.Windows.Controls.Grid>(view.Element);
        });
    }
}
