using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 单卡定向刷新（#883）的纯操作：<see cref="PanelRefreshOps.FindById"/> 的面板查找口径
/// 与 <see cref="PanelRefreshOps.SwapInPlace"/> 的原位替换语义（保持兄弟顺序、build 至多一次、失败不动容器）。
/// SwapInPlace 涉及 WPF 元素 → 建控件 + 交互 + 断言都在同一 STA 线程体内（同 RichNoteEditorTests 口径）。
/// </summary>
public class PanelRefreshOpsTests
{
    private static void Sta(Action body)
    {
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

    private static WindowConfig ConfigWith(params PanelItem[] panels)
    {
        var config = new WindowConfig();
        config.Panels.AddRange(panels);
        return config;
    }

    [Fact]
    public void FindById_顶层面板_命中()
    {
        var p = new PanelItem { Type = PanelType.TodoList };
        Assert.Same(p, PanelRefreshOps.FindById(ConfigWith(p), p.Id));
    }

    [Fact]
    public void FindById_分组内子面板_命中()
    {
        var child = new PanelItem { Type = PanelType.TodoList };
        var group = new PanelItem { Type = PanelType.Group, ChildPanels = new List<PanelItem> { child } };
        Assert.Same(child, PanelRefreshOps.FindById(ConfigWith(group), child.Id));
    }

    [Fact]
    public void FindById_未找到或入参为空_返回null()
    {
        var p = new PanelItem();
        Assert.Null(PanelRefreshOps.FindById(ConfigWith(p), "不存在的Id"));
        Assert.Null(PanelRefreshOps.FindById(null, p.Id));
        Assert.Null(PanelRefreshOps.FindById(ConfigWith(p), ""));
    }

    [Fact]
    public void SwapInPlace_命中第一容器_原位替换且保持顺序()
    {
        Sta(() =>
        {
            var before = new Border { Tag = "前" };
            var old = new Border { Tag = "p1" };
            var after = new Border { Tag = "后" };
            var container = new List<UIElement> { before, old, after };
            var fresh = new Border { Tag = "p1" };

            Assert.True(PanelRefreshOps.SwapInPlace("p1", () => fresh, container));
            Assert.Equal(3, container.Count);
            Assert.Same(before, container[0]);
            Assert.Same(fresh, container[1]);
            Assert.Same(after, container[2]);
        });
    }

    [Fact]
    public void SwapInPlace_第一容器未命中_落到第二容器()
    {
        Sta(() =>
        {
            var dynamic = new List<UIElement> { new Border { Tag = "别的卡" } };
            var old = new Border { Tag = "p1" };
            var pinned = new List<UIElement> { old };
            var fresh = new Border { Tag = "p1" };

            Assert.True(PanelRefreshOps.SwapInPlace("p1", () => fresh, dynamic, pinned));
            Assert.Same(fresh, pinned[0]);
            Assert.Single(dynamic);
        });
    }

    [Fact]
    public void SwapInPlace_未找到_返回false且不调build()
    {
        Sta(() =>
        {
            var container = new List<UIElement> { new Border { Tag = "别的卡" } };
            var built = 0;

            Assert.False(PanelRefreshOps.SwapInPlace("p1", () => { built++; return new Border(); }, container));
            Assert.Equal(0, built);
            Assert.Single(container);
        });
    }

    [Fact]
    public void SwapInPlace_构建失败_返回false且容器不动()
    {
        Sta(() =>
        {
            var old = new Border { Tag = "p1" };
            var container = new List<UIElement> { old };
            var built = 0;

            Assert.False(PanelRefreshOps.SwapInPlace("p1", () => { built++; return null; }, container));
            Assert.Equal(1, built);
            Assert.Same(old, container[0]);
        });
    }

    [Fact]
    public void SwapInPlace_非字符串Tag或无Tag_不误匹配()
    {
        Sta(() =>
        {
            var container = new List<UIElement> { new Border(), new Border { Tag = 42 } };
            Assert.False(PanelRefreshOps.SwapInPlace("p1", () => new Border(), container));
        });
    }
}