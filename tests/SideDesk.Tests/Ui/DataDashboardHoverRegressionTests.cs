using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 数据看板悬停缺陷（#890）的回归测试，钉住两处根因修复：
/// <list type="number">
/// <item><b>项身份稳定</b>：<see cref="DataDashboardSource.TryGetItems"/> 按数据项引用缓存包装对象，
/// 值更新不再换引用 → Repeat 增量判定（#657 批 2）命中 → 数据更新只重求值不整段重建 cell，
/// 宿主建卡时接的光标/右键/点击/tooltip 存活。</item>
/// <item><b>空 tip 归一为 null</b>：渲染器 tip/placeholder 槽位缺省时 apply("")，
/// 旧实现把 ToolTip="" 无条件设上去 → WPF 对非 null 空串照样弹空框。修复后空串归一为 null。</item>
/// </list>
/// WPF 元素线程亲和 + 数据回调经 Dispatcher 切回 UI 线程：建/改/断言同在一个 STA 线程（UiRendererTests 同款）。
/// </summary>
public class DataDashboardHoverRegressionTests
{
    private static readonly UiRegistries Reg = UiCardHost.Registries;

    /// <summary>幂等登记渲染期组合根所需服务（UiRendererTests.Sta 同款；AppContainerTests 会 Clear 全局登记）</summary>
    private static void EnsureContainer()
    {
        if (!SideDesk.Composition.AppContainer.IsRegistered<Settings>())
            SideDesk.Composition.AppContainer.Register(new Settings());
        if (!SideDesk.Composition.AppContainer.IsRegistered<ProgramRegistryManager>())
            SideDesk.Composition.AppContainer.Register(new ProgramRegistryManager());
        SideDesk.Composition.AppContainer.Register(() => new DataPollingService(
            SideDesk.Composition.AppContainer.Resolve<Settings>(),
            SideDesk.Composition.AppContainer.Resolve<ProgramRegistryManager>()));
        if (!SideDesk.Composition.AppContainer.IsRegistered<BackendWebSocketService>())
            SideDesk.Composition.AppContainer.Register(() => new BackendWebSocketService());
        if (!SideDesk.Composition.AppContainer.IsRegistered<SideDesk.Services.Plugins.PluginLoaderService>())
            SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.Plugins.PluginLoaderService());
    }

    private static void Sta(Action body)
    {
        EnsureContainer();
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw error;
    }

    private static UiNode Node(string type,
        Dictionary<string, string>? props = null,
        List<UiNode>? children = null) =>
        new(type,
            props ?? new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            children ?? new List<UiNode>(),
            null);

    private static UiDocument Doc(UiNode root) =>
        new() { Id = "test", Title = "@common.add", Root = root, Source = "test" };

    // ---------- 根因一：项身份稳定（DataDashboardSource 缓存包装对象）----------

    [Fact]
    public void TryGetItems_多次调用_同一数据项的包装引用稳定()
    {
        EnsureContainer();
        var items = new List<DataDashboardItem>
        {
            new() { VarKey = "a", Value = "1" },
            new() { VarKey = "b", Value = "2" },
        };
        using var src = new DataDashboardSource(items, 1);

        Assert.True(src.TryGetItems("d.items", out var first));
        Assert.True(src.TryGetItems("d.items", out var second));
        Assert.Equal(2, first.Count);
        // 逐项同引用：Repeat 的增量前缀判定正是按 ReferenceEquals 比的
        Assert.Same(first[0], second[0]);
        Assert.Same(first[1], second[1]);
    }

    [Fact]
    public void TryGetItems_值更新后_包装引用仍稳定()
    {
        EnsureContainer();
        var items = new List<DataDashboardItem> { new() { VarKey = "a", Value = "1" } };
        using var src = new DataDashboardSource(items, 1);

        Assert.True(src.TryGetItems("d.items", out var before));
        items[0].Value = "999";   // 模拟一次取数写值（DataUpdated 会触发 Changed → 重求值）
        Assert.True(src.TryGetItems("d.items", out var after));
        Assert.Same(before[0], after[0]);   // 值变了但身份不变 → 不整段重建
    }

    [Fact]
    public void TryGetItems_移除项后_缓存修剪且存活项引用不变()
    {
        EnsureContainer();
        var keep = new DataDashboardItem { VarKey = "keep", Value = "1" };
        var drop = new DataDashboardItem { VarKey = "drop", Value = "2" };
        var items = new List<DataDashboardItem> { keep, drop };
        using var src = new DataDashboardSource(items, 1);

        Assert.True(src.TryGetItems("d.items", out var first));
        var keepView = first[0];

        items.Remove(drop);
        Assert.True(src.TryGetItems("d.items", out var second));
        Assert.Single(second);
        Assert.Same(keepView, second[0]);   // 存活项身份不变

        // 缓存里只剩存活项（死引用被修剪，避免长期运行积累）。
        // 值类型是私有嵌套 ItemFields，泛型 Dictionary 不可协变 → 用非泛型 IDictionary 读 Count/Contains。
        var cache = (System.Collections.IDictionary)typeof(DataDashboardSource)
            .GetField("_fieldViews", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(src)!;
        Assert.Equal(1, cache.Count);
        Assert.True(cache.Contains(keep));
    }

    // ---------- 根因一 × Repeat：数据更新后 cell 元素与宿主接线存活 ----------

    [Fact]
    public void 数据更新后_看板cell不重建_光标与tooltip接线存活()
    {
        Sta(() =>
        {
            var items = new List<DataDashboardItem> { new() { VarKey = "a", Value = "42" } };
            using var src = new DataDashboardSource(items, 1);

            // 与 data-dashboard.yaml 同形：Repeat 套 Box 套 Text（值经绑定直通）
            var node = Node("Repeat", children: new List<UiNode>
            {
                Node("Box", children: new List<UiNode>
                {
                    Node("Text", props: new() { ["text"] = "{item.value}" }),
                }),
            }) with { RepeatSource = "d.items", RepeatAs = "item" };

            var panel = Assert.IsType<StackPanel>(UiRenderer.Build(Doc(node), Reg, src, null).Element);
            var cell = Assert.IsType<Border>(panel.Children[0]);
            var text = Assert.IsType<TextBlock>(cell.Child);
            Assert.Equal("42", text.Text);

            // 模拟宿主建卡时接的线（WireDashboardItemBehaviors：手型光标 + tooltip）
            cell.Cursor = Cursors.Hand;
            cell.ToolTip = "host-wired";

            // 一次取数写值 + 刷新（真实链路：DataUpdated → Changed → 重求值）
            items[0].Value = "99";
            src.Refresh();

            Assert.Same(cell, panel.Children[0]);          // 没整段重建（增量路径命中）
            Assert.Equal(Cursors.Hand, cell.Cursor);        // 光标接线存活
            Assert.Equal("host-wired", cell.ToolTip);       // tooltip 接线存活
            Assert.Equal("99", text.Text);                  // 值仍经重求值定向更新
        });
    }

    [Fact]
    public void 错误状态变化_惊叹号原地更新且cell不重建()
    {
        Sta(() =>
        {
            var item = new DataDashboardItem { VarKey = "a", Value = "42" };
            var items = new List<DataDashboardItem> { item };
            using var src = new DataDashboardSource(items, 1);
            var node = Node("Repeat", children: new List<UiNode>
            {
                Node("Box", children: new List<UiNode>
                {
                    Node("Text", props: new() { ["text"] = "{item.value}" }),
                    Node("Text", props: new() { ["text"] = "{item.errorMark}" }),
                }),
            }) with { RepeatSource = "d.items", RepeatAs = "item" };

            var panel = Assert.IsType<StackPanel>(UiRenderer.Build(Doc(node), Reg, src, null).Element);
            var cell = Assert.IsType<Border>(panel.Children[0]);
            var content = Assert.IsType<StackPanel>(cell.Child);
            var mark = Assert.IsType<TextBlock>(content.Children[1]);
            Assert.Equal("", mark.Text);

            item.LastError = "content_script_unavailable";
            src.Refresh();
            Assert.Same(cell, panel.Children[0]);
            Assert.Equal("!", mark.Text);

            item.LastError = null;
            src.Refresh();
            Assert.Same(cell, panel.Children[0]);
            Assert.Equal("", mark.Text);
        });
    }

    // ---------- 根因二：tip / placeholder 缺省或空串 → ToolTip 为 null ----------

    [Fact]
    public void Box_未声明tip_ToolTip为null()
    {
        Sta(() =>
        {
            var box = Assert.IsType<Border>(UiRenderer.Build(Doc(Node("Box")), Reg, null, null).Element);
            Assert.Null(box.ToolTip);   // 旧实现设 ""，WPF 弹空框
        });
    }

    [Fact]
    public void Box_tip空串_ToolTip为null()
    {
        Sta(() =>
        {
            var box = Assert.IsType<Border>(
                UiRenderer.Build(Doc(Node("Box", props: new() { ["tip"] = "" })), Reg, null, null).Element);
            Assert.Null(box.ToolTip);
        });
    }

    [Fact]
    public void Box_tip有值_ToolTip保留()
    {
        Sta(() =>
        {
            var box = Assert.IsType<Border>(
                UiRenderer.Build(Doc(Node("Box", props: new() { ["tip"] = "悬停提示" })), Reg, null, null).Element);
            Assert.Equal("悬停提示", box.ToolTip);
        });
    }

    [Fact]
    public void Button_未声明tip_ToolTip为null()
    {
        Sta(() =>
        {
            var btn = Assert.IsType<Button>(
                UiRenderer.Build(Doc(Node("Button", props: new() { ["text"] = "点我" })), Reg, null, null).Element);
            Assert.Null(btn.ToolTip);
        });
    }

    [Fact]
    public void TextBox_未声明placeholder_ToolTip为null()
    {
        Sta(() =>
        {
            var tb = Assert.IsType<TextBox>(UiRenderer.Build(Doc(Node("TextBox")), Reg, null, null).Element);
            Assert.Null(tb.ToolTip);
        });
    }
}