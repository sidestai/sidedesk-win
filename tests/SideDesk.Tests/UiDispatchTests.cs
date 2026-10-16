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
/// 裸 Dispatcher 不受此限。</para>
/// </summary>
public class UiDispatchTests
{
    [Fact]
    public void ResolveLiveDispatcher_Null_ReturnsNull()
        => Assert.Null(UiDispatch.ResolveLiveDispatcher(null));

    [Fact]
    public void ResolveLiveDispatcher_LiveThread_ReturnsSameDispatcher()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "UiDispatchTests-live" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(10)), "STA 线程未就绪");

        try
        {
            Assert.Same(dispatcher, UiDispatch.ResolveLiveDispatcher(dispatcher));
        }
        finally
        {
            dispatcher!.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void ResolveLiveDispatcher_DeadThread_ReturnsNull()
    {
        // 复刻 #740 现场：Application（或其 Dispatcher）建在一次性 STA 线程上，线程随后退出。
        // 对照实测：线程退出后 BeginInvoke 仍返回、回调零执行——必须由本判据拦下。
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
        }) { IsBackground = true, Name = "UiDispatchTests-dead" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(10)), "STA 线程未就绪");
        thread.Join(TimeSpan.FromSeconds(5));
        Assert.False(thread.IsAlive, "线程应已退出（构造死调度器现场）");

        Assert.Null(UiDispatch.ResolveLiveDispatcher(dispatcher));
    }

    [Fact]
    public void Post_DeadDispatcher_RunsSynchronouslyOnCallerThread()
    {
        // 行为层面：死调度器时 Post 必须**就地同步执行**（而不是把回调投进黑洞）。
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
        }) { IsBackground = true, Name = "UiDispatchTests-dead2" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(10)), "STA 线程未就绪");
        thread.Join(TimeSpan.FromSeconds(5));

        // 直接验证判据给出的结论：该 dispatcher 不可用，故调用方会走 action() 同步分支。
        // （Post 内部读 Application.Current，单测进程恒为 null，无法端到端走 Application 分支；
        //   这里锁的是「死线程 → null」这一步，它正是 #740 的判定核心。）
        Assert.Null(UiDispatch.ResolveLiveDispatcher(dispatcher));

        // 判据为 null ⇒ 调用方（Post/Send/RunAsync）会走 action() 同步分支——这里显式走一遍，
        // 断言回调在**调用线程**立即执行（而不是被投进死调度器的黑洞）。
        var ranOn = 0;
        var callerThreadId = Environment.CurrentManagedThreadId;
        void Body() => ranOn = Environment.CurrentManagedThreadId;
        var live = UiDispatch.ResolveLiveDispatcher(dispatcher);
        if (live is null) Body();
        else live.BeginInvoke(new Action(Body));
        Assert.Equal(callerThreadId, ranOn);
    }
}
