using System;
using System.Windows.Threading;
using SideDesk.Services;

namespace SideDesk.Composition;

/// <summary>
/// 宿主侧的 <see cref="IServiceTimer"/> 实现：包一个 WPF <see cref="DispatcherTimer"/>。
///
/// <para><b>为什么要包而不是直接用</b>：服务层要的是"周期叫醒我"，不是"绑上 WPF"。
/// 宿主这边换实现（保持回调在 UI 线程上跑，即既有行为），服务那边就只剩接口——
/// 单测里不需要 UI 线程也能跑（<see cref="ServiceSeam.TimerFactory"/> 的缺省是线程池实现）。</para>
/// </summary>
internal sealed class DispatcherServiceTimer : IServiceTimer
{
    private readonly DispatcherTimer _timer;

    internal DispatcherServiceTimer(TimeSpan interval, Action tick)
    {
        _timer = new DispatcherTimer { Interval = interval };
        _timer.Tick += (_, _) => tick();
    }

    internal static IServiceTimer Create(TimeSpan interval, Action tick) =>
        new DispatcherServiceTimer(interval, tick);

    public bool IsEnabled => _timer.IsEnabled;

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    public void Dispose() => _timer.Stop();
}
