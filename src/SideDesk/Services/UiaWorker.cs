using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SideDesk.Services;

/// <summary>
/// UIA 跨进程调用专用工作器：单条 STA 后台线程串行执行全部 UI Automation 调用。
/// UIAutomationCore 客户端提供程序对多线程并发重入不安全：焦点监测（500ms 轮询）与窗口日志（5s）
/// 原先各自从线程池 / Timer 线程（MTA）进入 UIA，Edge/Chromium 提供程序竞态时异常会抛在
/// try/catch 覆盖不到的提供程序回调线程上，直接带走进程（#750）。
/// 串行 + STA 公寓贴合 UIA 的 COM 预期；工作线程顶层兜底保证托管异常永不外逸为未处理异常。
/// </summary>
internal static class UiaWorker
{
    /// <summary>单次调用结局：成功 / 等待超时（调用仍在队列里跑完）/ 调用抛异常</summary>
    internal enum Outcome { Ok, Timeout, Faulted }

    private sealed class WorkItem
    {
        public Func<object?> Call = static () => null;
        public object? Result;
        public Outcome State = Outcome.Faulted;
        public readonly ManualResetEventSlim Done = new(false);
    }

    private static readonly BlockingCollection<WorkItem> _queue = new(new ConcurrentQueue<WorkItem>());
    private static readonly object _startLock = new();
    private static Thread? _thread;

    /// <summary>在 UIA 工作线程上执行调用并等待至多 timeoutMs；超时返回 Timeout（不中止底层 COM 调用）</summary>
    internal static Outcome Run(Func<object?> call, int timeoutMs, out object? result)
    {
        result = null;
        EnsureThread();
        var item = new WorkItem { Call = call };
        _queue.Add(item);
        if (!item.Done.Wait(timeoutMs))
            return Outcome.Timeout;
        result = item.Result;
        return item.State;
    }

    private static void EnsureThread()
    {
        lock (_startLock)
        {
            if (_thread is { IsAlive: true }) return;
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = "SideDesk.UiaWorker"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    private static void Loop()
    {
        foreach (var item in _queue.GetConsumingEnumerable())
        {
            try
            {
                item.Result = item.Call();
                item.State = Outcome.Ok;
            }
            catch (Exception ex)
            {
                // 顶层兜底：UIA 提供程序异常（含 UIAutomationClientSideProviders 的 NRE/IOException）
                // 绝不能以未处理异常形式逃出本线程——那会直接终止进程
                item.State = Outcome.Faulted;
                Framework.RuntimeLog.Debug($"[UiaWorker] UIA 调用异常：{ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                item.Done.Set();
            }
        }
    }
}
