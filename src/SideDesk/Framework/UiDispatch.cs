using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SideDesk.Framework;

/// <summary>
/// UI 线程调度统一入口（#340 Dispatcher 收口）：Views/Controls 层不再直写
/// <c>Dispatcher.Invoke/BeginInvoke</c>，统一经此封装——集中兜底（Application.Current 为 null 时
/// 直接执行）、统一优先级语义、便于单测替身注入。
/// </summary>
public static class UiDispatch
{
    /// <summary>在 UI 线程异步执行（等价 BeginInvoke），不等待完成</summary>
    public static void Post(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        var app = Application.Current;
        if (app == null) { action(); return; }
        app.Dispatcher.BeginInvoke(action, priority);
    }

    /// <summary>在 UI 线程同步执行（等价 Invoke），阻塞至完成</summary>
    public static void Send(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        var app = Application.Current;
        if (app == null) { action(); return; }
        app.Dispatcher.Invoke(action, priority);
    }

    /// <summary>在 UI 线程异步执行并返回 Task（等价 InvokeAsync）</summary>
    public static Task RunAsync(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        var app = Application.Current;
        if (app == null) { action(); return Task.CompletedTask; }
        return app.Dispatcher.InvokeAsync(action, priority).Task;
    }
}
