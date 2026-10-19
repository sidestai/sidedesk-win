using System;
using System.Threading;
using System.Windows.Threading;
using SideDesk.Framework;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// <see cref="UiDispatch"/> 的**死调度器兜底**（#740）：<c>Application.Current</c> 非 null 不代表
/// 它的 Dispatcher 还能执行回调——宿主线程退出后 <c>BeginInvoke</c> 不抛异常却永不执行。
///
/// <para><b>为什么能在这测</b>：判据 <see cref="UiDispatch.ResolveLiveDispatcher"/> 只依赖
/// <see cref="Dispatcher.Thread"/>，不碰 <c>Application.Current</c>——单测进程的硬前提是
/// 「不得出现 WPF Application」（见 <c>DeveloperSettingsPageSmokeTests</c> 类注释：
/// 裸 Application 会让 <c>(App)Application.Current</c> 硬转换抛 InvalidCastException 污染全进程）。
/// 裸 <see cref="Dispatcher"/> 不受此限。</para>
///
/// <para><b>刻意不起消息泵</b>（不调 <c>Dispatcher.Run</c>）：本判据只看线程存活，不需要泵；
/// 少一层消息循环 = 少一份与测试宿主其它线程的时序纠缠（本档在 Wine 下有已知的 IOCP 偶发崩溃，
/// 见 #660——测试自身不该再添线程/消息循环这类非必要活动）。</para>
/// </summary>
public class UiDispatchTests
{
    /// <summary>起一条 STA 线程并持有其 Dispatcher；由调用方决定何时放它退出。</summary>
    private static Thread StartDispatcherThread(ManualResetEventSlim created, out Dispatcher? dispatcher,
        ManualResetEventSlim? keepAlive = null)
    {
        Dispatcher? local = null;
        var thread = new Thread(() =>
        {
            local = Dispatcher.CurrentDispatcher;   // 建立绑定本线程的 Dispatcher（不起泵）
            created.Set();
            keepAlive?.Wait(TimeSpan.FromSeconds(30));
        })
        { IsBackground = true, Name = "UiDispatchTests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        created.Wait(TimeSpan.FromSeconds(10));
        dispatcher = local;
        return thread;
    }

    [Fact]
    public void ResolveLiveDispatcher_Null_ReturnsNull()
        => Assert.Null(UiDispatch.ResolveLiveDispatcher(null));

    [Fact]
    public void ResolveLiveDispatcher_LiveThread_ReturnsSameDispatcher()
    {
        using var created = new ManualResetEventSlim(false);
        using var keepAlive = new ManualResetEventSlim(false);
        var thread = StartDispatcherThread(created, out var dispatcher, keepAlive);
        try
        {
            Assert.NotNull(dispatcher);
            Assert.True(thread.IsAlive, "线程应仍存活");
            Assert.Same(dispatcher, UiDispatch.ResolveLiveDispatcher(dispatcher));
        }
        finally
        {
            keepAlive.Set();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void ResolveLiveDispatcher_DeadThread_ReturnsNull()
    {
        // 复刻 #740 现场：Dispatcher 建在一次性 STA 线程上，线程随后退出。
        // 对照实测：线程退出后 BeginInvoke 仍正常返回、回调零执行——必须由本判据拦下。
        using var created = new ManualResetEventSlim(false);
        var thread = StartDispatcherThread(created, out var dispatcher);
        thread.Join(TimeSpan.FromSeconds(5));
        Assert.False(thread.IsAlive, "线程应已退出（构造死调度器现场）");

        Assert.Null(UiDispatch.ResolveLiveDispatcher(dispatcher));
    }

    [Fact]
    public void DeadDispatcher_ResolvesToNull_SoCallerRunsSynchronously()
    {
        // 行为层：判据给 null ⇒ 调用方（Post/Send/RunAsync）走 action() 同步分支，
        // 回调在**调用线程**立即执行，而不是被投进死调度器的黑洞（#740 的静默丢弃）。
        using var created = new ManualResetEventSlim(false);
        var thread = StartDispatcherThread(created, out var dispatcher);
        thread.Join(TimeSpan.FromSeconds(5));

        var live = UiDispatch.ResolveLiveDispatcher(dispatcher);
        Assert.Null(live);

        var ranOn = 0;
        var callerThreadId = Environment.CurrentManagedThreadId;
        Action body = () => ranOn = Environment.CurrentManagedThreadId;
        if (live is null) body(); else live.BeginInvoke(body);
        Assert.Equal(callerThreadId, ranOn);
    }
}
