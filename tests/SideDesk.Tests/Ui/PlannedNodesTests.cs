using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Framework;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// #238 兑现的四个 planned 节点（List / Badge / CalendarGrid / FileDrop）的行为钉：
/// 空态文案、徽标文本、月历的偏移与高亮、拖放区的事件声明。
///
/// <para>绑定值写在 <c>props</c> 里（<c>{path}</c>），没有单独的 <c>bind</c> 块 —— 后者是早期草稿的错觉，
/// 夹具第一次就是栽在这上面（itemCount/days/firstDay 全没生效）。</para>
/// </summary>
public class PlannedNodesTests
{
    private static readonly UiRegistries Reg = UiCardHost.Registries;

    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    private sealed class Src : IUiDataSource
    {
        public readonly Dictionary<string, object?> Values = new(StringComparer.Ordinal);
#pragma warning disable CS0067 // 夹具数据静态，事件按契约要求声明但永不触发
        public event Action? Changed;
#pragma warning restore CS0067
        public bool TryGet(string path, out object? value) => Values.TryGetValue(path, out value);
    }

    private static UIElement Build(string yaml, IUiDataSource? src)
    {
        var doc = UiDocumentLoader.Load(yaml, "test.yaml", out var errs);
        Assert.True(doc != null && errs.Count == 0, "声明未通过校验：" + string.Join(" | ", errs));
        return UiRenderer.Build(doc!, Reg, src, null).Element;
    }

    [Fact]
    public void List_空态_显示emptyText() => Sta(() =>
    {
        var src = new Src();
        src.Values["x.count"] = 0d;
        var el = Build("""
schema: sideui/v1
id: t-list
title: "@common.notice"
body:
  type: List
  props:
    spacing: 4
    emptyText: "@common.notice"
    itemCount: "{x.count}"
""", src);
        var panel = Assert.IsType<StackPanel>(el);
        var tip = Assert.IsType<TextBlock>(panel.Children[0]);
        Assert.Contains(Lang.T("common.notice"), tip.Text);
    });

    [Fact]
    public void Badge_文本来自槽位() => Sta(() =>
    {
        var el = Build("""
schema: sideui/v1
id: t-badge
title: "@common.notice"
body:
  type: Badge
  props:
    text: "@common.notice"
""", null);
        var border = Assert.IsType<Border>(el);
        var tb = Assert.IsType<TextBlock>(border.Child);
        Assert.Contains(Lang.T("common.notice"), tb.Text);
    });

    [Fact]
    public void CalendarGrid_月初偏移与高亮() => Sta(() =>
    {
        var src = new Src();
        src.Values["c.days"] = "1,2,3";
        src.Values["c.marked"] = "2";
        src.Values["c.first"] = 2d;
        var el = Build("""
schema: sideui/v1
id: t-cal
title: "@common.notice"
body:
  type: CalendarGrid
  props:
    firstDay: "{c.first}"
    days: "{c.days}"
    marked: "{c.marked}"
""", src);
        var root = Assert.IsType<StackPanel>(el);
        var grid = Assert.IsType<System.Windows.Controls.Primitives.UniformGrid>(root.Children[^1]);
        Assert.Equal(7, grid.Columns);
        Assert.Equal(5, grid.Children.Count);   // 2 个空位 + 3 天
    });

    [Fact]
    public void FileDrop_声明事件才可拖放() => Sta(() =>
    {
        var el = Build("""
schema: sideui/v1
id: t-drop
title: "@common.notice"
body:
  type: FileDrop
  props:
    hint: "@common.notice"
  events:
    drop: test.drop
""", null);
        var box = Assert.IsType<Border>(el);
        Assert.True(box.AllowDrop);
    });
}
