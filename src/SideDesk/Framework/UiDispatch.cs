using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SideDesk.Framework;

/// <summary>
/// UI 线程调度统一入口（#340 Dispatcher 收口）：Views/Controls 层不再直写
/// <c>Dispatcher.Invoke/BeginInvoke</c>，统一经此封装——集中兜底（Application.Current 为 null 时
/// 直接执行）、统一优先级语义、便于单测替身注入。
///
/// <para><b>死调度器兜底（#740）</b>：<c>Application.Current</c> 非 null **不等于**它的 Dispatcher 还活着。
/// <c>Application</c> 是进程级的、绑定在**创建它的线程**上；该线程退出后对象仍在（<c>Current</c> 返回非 null），
/// 但 <c>Dispatcher.Thread.IsAlive == false</c>，此时 <c>BeginInvoke</c> **不抛异常却永不执行回调**——
/// 任务被静默吞掉。实测（Windows 11 / .NET 10）：线程退出的 <c>Dispatcher</c>，<c>BeginInvoke</c> 正常返回、
/// 回调零执行。集成测试程序集里 19 个兄弟测试类各自建 <c>new SideDesk.App()</c> 于**一次性 STA 线程**，
/// 谁先跑到谁就把 <c>Application.Current</c> 建在自己的短命线程上，于是后来所有 <c>BeginInvoke</c> 全部落空——
/// 这正是 <c>VoiceHotkeyHookE2ETests</c>「单独跑必绿、完整档必红」的根因（#740）。
/// 判据用 <see cref="Dispatcher.Thread"/> 的存活态，不用 <c>HasShutdownStarted</c>：后者在线程被
/// <c>Thread.Join</c>／自然退出时仍为 <c>false</c>（实测），挡不住这个形态。</para>
/// </summary>
public static class UiDispatch
{
    /// <summary>
    /// 从候选 Dispatcher 选出**可安全投递**的那个：线程仍存活才可用，否则返回 null（退化为同步执行）。
    /// 单列为纯函数是为了可单测——单测工程有「进程内不得出现 WPF Application」硬前提
    /// （见 <c>DeveloperSettingsPageSmokeTests</c> 类注释），故判据不能依赖 <c>Application.Current</c>；
    /// 这个映射不碰 Application，用裸 <see cref="Dispatcher"/> 即可覆盖（#740）。
    /// </summary>
    internal static Dispatcher? ResolveLiveDispatcher(Dispatcher? dispatcher)
        => dispatcher is { Thread.IsAlive: true } ? dispatcher : null;

    /// <summary>当前 Application 的 Dispatcher 是否可用于投递（非 null 且其线程仍存活）。</summary>
    private static Dispatcher? LiveDispatcher()
        => ResolveLiveDispatcher(Application.Current?.Dispatcher);

    /// <summary>在 UI 线程异步执行（等价 BeginInvoke），不等待完成</summary>
    public static void Post(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        var dispatcher = LiveDispatcher();
        if (dispatcher == null) { action(); return; }
        dispatcher.BeginInvoke(action, priority);
    }

    /// <summary>在 UI 线程同步执行（等价 Invoke），阻塞至完成</summary>
    public static void Send(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        var dispatcher = LiveDispatcher();
        if (dispatcher == null) { action(); return; }
        dispatcher.Invoke(action, priority);
    }

    /// <summary>在 UI 线程异步执行并返回 Task（等价 InvokeAsync）</summary>
    public static Task RunAsync(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        var dispatcher = LiveDispatcher();
        if (dispatcher == null) { action(); return Task.CompletedTask; }
        return dispatcher.InvokeAsync(action, priority).Task;
    }
}
