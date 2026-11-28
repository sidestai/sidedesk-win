using System;
using System.Collections.Generic;
using SideDesk.Controls;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 卡片自持资源按卡分桶登记（#883）：归属随构建中的卡 Id、定向释放只动该卡、
/// 全量释放清所有桶、单个释放动作抛异常不中断其余释放。
/// </summary>
public class PanelResourceRegistryTests
{
    [Fact]
    public void Track_归属当前构建卡_DisposePanel只释放该卡()
    {
        var reg = new PanelResourceRegistry();
        var released = new List<string>();
        reg.BuildingPanelId = "a";
        reg.Track(() => released.Add("a1"));
        reg.Track(() => released.Add("a2"));
        reg.BuildingPanelId = "b";
        reg.Track(() => released.Add("b1"));

        reg.DisposePanel("a");
        Assert.Equal(new[] { "a1", "a2" }, released);

        reg.DisposePanel("a");   // 已释放过：幂等空操作
        Assert.Equal(new[] { "a1", "a2" }, released);

        reg.DisposeAll();
        Assert.Equal(new[] { "a1", "a2", "b1" }, released);
    }

    [Fact]
    public void Track_未归属_进空键桶随全量释放()
    {
        var reg = new PanelResourceRegistry();
        var released = 0;
        reg.BuildingPanelId = null;
        reg.Track(() => released++);

        reg.DisposePanel("任意卡");
        Assert.Equal(0, released);

        reg.DisposeAll();
        Assert.Equal(1, released);
    }

    [Fact]
    public void DisposeAll_清空后再次释放_不重复执行()
    {
        var reg = new PanelResourceRegistry();
        var released = 0;
        reg.BuildingPanelId = "a";
        reg.Track(() => released++);

        reg.DisposeAll();
        reg.DisposeAll();
        Assert.Equal(1, released);
    }

    [Fact]
    public void 释放动作抛异常_不中断其余释放()
    {
        var reg = new PanelResourceRegistry();
        var released = new List<string>();
        reg.BuildingPanelId = "a";
        reg.Track(() => throw new InvalidOperationException("boom"));
        reg.Track(() => released.Add("幸存"));

        reg.DisposePanel("a");
        Assert.Equal(new[] { "幸存" }, released);
    }
}