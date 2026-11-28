using System;
using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

public class DataPollingWindowLifecycleTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;

    [Fact]
    public void AppModeWindow_显示后仍可复用_销毁后清除失效句柄()
    {
        Sta(() =>
        {
            ClearOwnedWindows();
            using var source = new HwndSource(new HwndSourceParameters("sidedesk-window-lifecycle-test"));
            var hwnd = source.Handle;
            try
            {
                InvokeRegistry("Register", hwnd, "group-1", new[] { "https://example.com/" }, true, Environment.ProcessId);
                InvokeRegistry("MarkShown", hwnd);

                Assert.Equal(hwnd, InvokeRegistry("FindReusable", "group-1"));
                Assert.Null(InvokeRegistry("FindReusable", "other-profile|group-1"));
                Assert.False((bool)InvokeRegistry("IsHidden", hwnd)!);
            }
            finally
            {
                source.Dispose();
                Assert.Null(InvokeRegistry("FindReusable", "group-1"));
                ClearOwnedWindows();
            }
        });
    }

    [Fact]
    public void AppModeWindow_重复登记不会改写窗口归属()
    {
        Sta(() =>
        {
            ClearOwnedWindows();
            using var source = new HwndSource(new HwndSourceParameters("sidedesk-window-ownership-test"));
            try
            {
                Assert.True((bool)InvokeRegistry("Register", source.Handle, "group-1",
                    new[] { "https://example.com/" }, true, Environment.ProcessId)!);
                Assert.False((bool)InvokeRegistry("Register", source.Handle, "group-2",
                    new[] { "https://example.org/" }, true, Environment.ProcessId)!);
                Assert.Equal(source.Handle, InvokeRegistry("FindReusable", "group-1"));
                Assert.Null(InvokeRegistry("FindReusable", "group-2"));
            }
            finally
            {
                ClearOwnedWindows();
            }
        });
    }

    [Fact]
    public void LaunchArguments_自动取数使用App模式并带隐藏参数()
    {
        var method = typeof(DataPollingService).GetMethod("BuildAppModeArguments", PrivateStatic)!;
        Assert.NotNull(method);
        var args = (string)method!.Invoke(null, new object[]
        {
            "https://qoder.cn/account/usage", true, "C:\\browser-profile"
        })!;
        Assert.StartsWith("--app=\"https://qoder.cn/account/usage\"", args);
        Assert.DoesNotContain("--new-window", args);
        Assert.Contains("--start-minimized", args);
        Assert.Contains("--window-position=-32000,-32000", args);
        Assert.Contains("--user-data-dir=\"C:\\browser-profile\"", args);
    }

    [Fact]
    public void BrowserUrlMatches_忽略认领片段但要求路径与查询一致()
    {
        var trackerType = typeof(DataPollingService).Assembly.GetType("SideDesk.Services.DataDashboardAppWindowTracker")!;
        var method = trackerType.GetMethod("BrowserUrlMatches", PrivateStatic)!;
        Assert.NotNull(method);
        Assert.True((bool)method!.Invoke(null, new object[]
        {
            "https://qoder.cn/account/usage#sidedesk-window=token",
            "https://qoder.cn/account/usage"
        })!);
        Assert.True((bool)method.Invoke(null, new object[]
        {
            "https://console.ctyun.cn/network/index/#/vpc/sec?project_id=0&sidedesk-window=token",
            "https://console.ctyun.cn/network/index/#/vpc/sec?project_id=0"
        })!);
        Assert.False((bool)method.Invoke(null, new object[]
        {
            "https://qoder.cn/account/usage?view=day#sidedesk-window=token",
            "https://qoder.cn/account/usage?view=month"
        })!);
    }

    [Fact]
    public async Task ExtensionFetch_无关扩展先返回未打开_等待其他扩展应答()
    {
        using var service = NewService();
        ClearPendingFetches();
        var requestId = Guid.NewGuid().ToString("N");
        var firstClient = Guid.NewGuid();
        var secondClient = Guid.NewGuid();
        var request = CreateFetchRequest(firstClient, secondClient);
        PendingFetches()[requestId] = request;
        try
        {
            service.HandleExtensionFetchResult(firstClient, requestId, "v", false, "", "tab_not_open");
            var completion = CompletionTask(request);
            Assert.False(completion.IsCompleted);

            service.HandleExtensionFetchResult(secondClient, requestId, "v", true, "42", "");
            Assert.True(completion.IsCompletedSuccessfully);
            var result = await completion;
            Assert.True(result.ok);
            Assert.Equal("42", result.value);
        }
        finally
        {
            PendingFetches().Remove(requestId);
        }
    }

    [Fact]
    public async Task ExtensionFetch_所有扩展都返回未打开_才形成自动开窗结果()
    {
        using var service = NewService();
        ClearPendingFetches();
        var requestId = Guid.NewGuid().ToString("N");
        var firstClient = Guid.NewGuid();
        var secondClient = Guid.NewGuid();
        var request = CreateFetchRequest(firstClient, secondClient);
        PendingFetches()[requestId] = request;
        try
        {
            service.HandleExtensionFetchResult(firstClient, requestId, "v", false, "", "tab_not_open");
            service.HandleExtensionFetchResult(secondClient, requestId, "v", false, "", "tab_not_open");

            var completion = CompletionTask(request);
            Assert.True(completion.IsCompletedSuccessfully);
            var result = await completion;
            Assert.False(result.ok);
            Assert.Equal("tab_not_open", result.error);
        }
        finally
        {
            PendingFetches().Remove(requestId);
        }
    }

    [Fact]
    public async Task ExtensionFetch_非预期客户端应答不参与汇总()
    {
        using var service = NewService();
        ClearPendingFetches();
        var requestId = Guid.NewGuid().ToString("N");
        var expectedClient = Guid.NewGuid();
        var request = CreateFetchRequest(expectedClient);
        PendingFetches()[requestId] = request;
        try
        {
            service.HandleExtensionFetchResult(Guid.NewGuid(), requestId, "v", false, "", "tab_not_open");
            Assert.False(CompletionTask(request).IsCompleted);
            Assert.False((bool)request.GetType().GetProperty("AllTabNotOpen")!.GetValue(request)!);

            service.HandleExtensionFetchResult(expectedClient, requestId, "v", false, "", "reloading");
            Assert.True(CompletionTask(request).IsCompletedSuccessfully);
        }
        finally
        {
            PendingFetches().Remove(requestId);
        }
    }

    [Fact]
    public void ExtensionPush_失败保留旧值并标记错误_成功清除错误()
    {
        using var service = NewService();
        var item = new DataDashboardItem { VarKey = "v.error", Value = "42", LastUpdated = new DateTime(2026, 11, 24, 9, 0, 0) };
        ((List<DataDashboardItem>)typeof(DataPollingService)
            .GetField("_items", PrivateInstance)!.GetValue(service)!).Add(item);

        service.HandleExtensionFetchResult(Guid.NewGuid(), "", "v.error", false, "", "content_script_unavailable");

        Assert.Equal("42", item.Value);
        Assert.Equal(new DateTime(2026, 11, 24, 9, 0, 0), item.LastUpdated);
        Assert.Equal("content_script_unavailable", item.LastError);

        service.HandleExtensionFetchResult(Guid.NewGuid(), "", "v.error", true, "99", "");
        Assert.Equal("99", item.Value);
        Assert.Null(item.LastError);
    }

    [Fact]
    public void AppModeWindow_退出后禁止迟到登记()
    {
        Sta(() =>
        {
            ClearOwnedWindows();
            InvokeRegistry("Shutdown", new Action<IntPtr>(_ => { }));
            using var source = new HwndSource(new HwndSourceParameters("sidedesk-window-shutdown-test"));
            Assert.False((bool)InvokeRegistry("Register", source.Handle, "group-1", new[] { "https://example.com/" }, true, Environment.ProcessId)!);
            Assert.Null(InvokeRegistry("FindReusable", "group-1"));
            ClearOwnedWindows();
        });
    }

    private static DataPollingService NewService()
    {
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

    private static object CreateFetchRequest(params Guid[] clients)
    {
        var type = typeof(DataPollingService).Assembly.GetType("SideDesk.Services.ExtensionFetchRequest")!;
        return Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, new object[] { clients }, null)!;
    }

    private static Task<(bool ok, string value, string error)> CompletionTask(object request)
    {
        var completion = (TaskCompletionSource<(bool ok, string value, string error)>)request.GetType()
            .GetProperty("Completion", PrivateInstance | BindingFlags.Public)!.GetValue(request)!;
        return completion.Task;
    }

    private static object? InvokeRegistry(string name, params object?[] args)
    {
        var type = typeof(DataPollingService).Assembly.GetType("SideDesk.Services.DataDashboardWindowRegistry")!;
        return type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);
    }

    private static void ClearOwnedWindows() => InvokeRegistry("Reset");

    private static IDictionary PendingFetches()
        => (IDictionary)typeof(DataPollingService).GetField("_extensionFetchPending", PrivateStatic)!.GetValue(null)!;

    private static void ClearPendingFetches() => PendingFetches().Clear();

    private static void Sta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
