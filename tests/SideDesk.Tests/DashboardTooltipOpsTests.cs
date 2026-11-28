using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 数据看板项悬停「最后更新时间」（#888）的回归测试。
/// 测试宿主无语言词典，Lang.T/TF 回退返回键 —— 文本断言比对同一调用的结果（AboutSettingsViewModelTests 同款约定）。
/// UpdateItemValue 是私有方法且公开路径全带 SQLite/定时器副作用，经反射直调（RichNoteEditorTests 同款约定）。
/// </summary>
public class DashboardTooltipOpsTests
{
    private static DataPollingService NewService()
    {
        // 构造注入 Settings/ProgramRegistryManager，构造会订阅后端 WS —— 登记幂等（UiRendererTests 同款）
        if (!SideDesk.Composition.AppContainer.IsRegistered<Settings>())
            SideDesk.Composition.AppContainer.Register(new Settings());
        if (!SideDesk.Composition.AppContainer.IsRegistered<ProgramRegistryManager>())
            SideDesk.Composition.AppContainer.Register(new ProgramRegistryManager());
        if (!SideDesk.Composition.AppContainer.IsRegistered<BackendWebSocketService>())
            SideDesk.Composition.AppContainer.Register(() => new BackendWebSocketService());
        return new DataPollingService(
            SideDesk.Composition.AppContainer.Resolve<Settings>(),
            SideDesk.Composition.AppContainer.Resolve<ProgramRegistryManager>());
    }

    private static void InvokeUpdate(DataPollingService svc, DataDashboardItem item, string value)
    {
        var m = typeof(DataPollingService).GetMethod("UpdateItemValue", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(m);
        m!.Invoke(svc, new object[] { item, value });
    }

    private static void InvokeError(DataPollingService svc, DataDashboardItem item, string error)
    {
        var m = typeof(DataPollingService).GetMethod("UpdateItemError", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(m);
        m!.Invoke(svc, new object[] { item, error });
    }

    [Fact]
    public void BuildText_未更新显示尚未更新文案()
    {
        Assert.Equal(Framework.Lang.T("data.notYetUpdated"), DashboardTooltipOps.BuildText(null));
    }

    [Fact]
    public void BuildText_时间戳格式化到秒()
    {
        var ts = new DateTime(2026, 11, 18, 9, 5, 3);
        // 期望串独立构造（不复制实现的 ToString 格式），钉住「年-月-日 时:分:秒」契约
        var expect = $"{ts.Year:D4}-{ts.Month:D2}-{ts.Day:D2} {ts.Hour:D2}:{ts.Minute:D2}:{ts.Second:D2}";
        Assert.Equal(Framework.Lang.TF("data.lastUpdatedAt", expect), DashboardTooltipOps.BuildText(ts));
    }

    [Fact]
    public void BuildItemText_错误时显示错误码与手动处理提示()
    {
        var item = new DataDashboardItem { LastError = "timeout" };
        var text = DashboardTooltipOps.BuildItemText(item);
        Assert.Contains(Framework.Lang.T("common.failedToFetch"), text);
        Assert.Contains("timeout", text);
        Assert.Contains(Framework.Lang.T("data.clickToOpenPageAndFix"), text);
    }

    [Fact]
    public void LastError_不进入持久化或云同步数据()
    {
        var item = new DataDashboardItem { LastError = "timeout" };
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(item);
        Assert.DoesNotContain("LastError", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdateItemValue_写值同时打戳()
    {
        using var svc = NewService();
        var item = new DataDashboardItem { VarKey = "t.stamp" };
        Assert.Null(item.LastUpdated);
        var before = DateTime.Now;
        InvokeUpdate(svc, item, "42");
        var after = DateTime.Now;
        Assert.Equal("42", item.Value);
        Assert.NotNull(item.LastUpdated);
        Assert.InRange(item.LastUpdated!.Value, before, after);
    }

    [Fact]
    public void UpdateItemValue_重复实例同步值与时间戳()
    {
        using var svc = NewService();
        var item = new DataDashboardItem { VarKey = "t.dup" };
        var dup = new DataDashboardItem { VarKey = "t.dup" };
        // 直接填分组表模拟 SyncFromConfigs 的去重结果（公开路径带 SQLite/定时器副作用，不入单测）
        var groups = (Dictionary<string, List<DataDashboardItem>>)typeof(DataPollingService)
            .GetField("_itemGroups", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(svc)!;
        var key = DataPollingService.GetItemIdentity(item);
        groups[key] = new List<DataDashboardItem> { item, dup };

        var events = new List<string>();
        svc.DataUpdated += (id, _) => events.Add(id);
        InvokeUpdate(svc, item, "7");

        Assert.Equal("7", dup.Value);
        Assert.Equal(item.LastUpdated, dup.LastUpdated);
        Assert.NotNull(dup.LastUpdated);
        Assert.Contains(item.Id, events);
        Assert.Contains(dup.Id, events);
    }

    [Fact]
    public void UpdateItemError_重复实例同步错误且成功后清除()
    {
        using var svc = NewService();
        var item = new DataDashboardItem { VarKey = "t.error.dup", Value = "7" };
        var dup = new DataDashboardItem { VarKey = "t.error.dup", Value = "7" };
        var groups = (Dictionary<string, List<DataDashboardItem>>)typeof(DataPollingService)
            .GetField("_itemGroups", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(svc)!;
        groups[DataPollingService.GetItemIdentity(item)] = new List<DataDashboardItem> { item, dup };

        InvokeError(svc, item, "timeout");
        Assert.Equal("timeout", item.LastError);
        Assert.Equal("timeout", dup.LastError);
        Assert.Equal("7", dup.Value);

        InvokeUpdate(svc, item, "8");
        Assert.Null(item.LastError);
        Assert.Null(dup.LastError);
        Assert.Equal("8", dup.Value);
    }

    [Fact]
    public void Attach_悬停时现算时间戳()
    {
        Sta(() =>
        {
            var cell = new Border();
            var item = new DataDashboardItem();
            DashboardTooltipOps.Attach(cell, item);
            // 初值非空保证 ToolTipOpening 可触发；未更新显示占位
            Assert.Equal(DashboardTooltipOps.BuildText(null), cell.ToolTip);

            item.LastUpdated = new DateTime(2026, 11, 18, 14, 30, 5);
            // ToolTipEventArgs 构造器是 internal：反射建实例并显式指定路由事件，模拟 ToolTipService 的悬停触发
            var args = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { true }, null)!;
            args.RoutedEvent = ToolTipService.ToolTipOpeningEvent;
            cell.RaiseEvent(args);
            Assert.Equal(DashboardTooltipOps.BuildText(item.LastUpdated), cell.ToolTip);
        });
    }

    /// <summary>WPF 元素线程亲和：建、改、断言同在一个 STA 线程（UiRendererTests 同款）</summary>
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
        if (error != null) throw error;
    }
}