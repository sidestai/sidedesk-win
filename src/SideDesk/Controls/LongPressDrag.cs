using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SideDesk.Controls;

/// <summary>
/// 长按抓取拖拽基元（#93，手机式交互；卡片调序与快捷组子图标共用）：
/// 按住元素 ≥450ms 即"抓起"并执行 <paramref name="drag"/>（内含 DoDragDrop，阻塞至松手）——
/// 等待期内松手 = 普通点击放行（按钮照常）；等待期内移动超系统阈值 = 判为划动，取消抓取资格。
/// 取代"移动超阈值立即拖"的旧模式（点击稍带移动即误触，用户报"拖拽不好用"的根源）。
/// </summary>
internal static class LongPressDrag
{
    /// <summary>按下时序的现场：相对 <c>fe</c> 的位置 + 真正被按到的元素（容器级挂载时靠它命中行、避开文本框）。</summary>
    public readonly record struct PressInfo(Point Position, object? OriginalSource);

    /// <summary>
    /// 挂载长按拖拽（每元素一次）。
    /// </summary>
    /// <param name="fe">承载元素</param>
    /// <param name="drag">抓起动作：构造 DataObject 并调 DoDragDrop；抓起/放下反馈也在这里做</param>
    /// <param name="canGrab">按下时序的资格判定（如"必须按在标题栏手柄上"），null = 整个元素可抓</param>
    /// <param name="delay">长按时长，默认 450ms</param>
    public static void Attach(FrameworkElement fe, Action drag, Func<object?, bool>? canGrab = null, TimeSpan? delay = null)
        => AttachCore(fe, _ => drag(), canGrab, null, delay);

    /// <summary>
    /// 带「按下现场」的重载（#845 行拖拽调序用）：抓取动作需要知道按在了容器的哪个位置
    /// （据此命中被拖的行），资格判定同理。语义与无参重载一致。
    /// </summary>
    public static void Attach(FrameworkElement fe, Action<PressInfo> drag, Func<PressInfo, bool>? canGrab = null, TimeSpan? delay = null)
        => AttachCore(fe, drag, null, canGrab, delay);

    private static void AttachCore(FrameworkElement fe, Action<PressInfo> drag,
                                   Func<object?, bool>? canGrab, Func<PressInfo, bool>? canGrabAt, TimeSpan? delay)
    {
        var d = delay ?? TimeSpan.FromMilliseconds(450);
        DispatcherTimer? timer = null;
        Point start = default;
        PressInfo press = default;
        bool armed = false;

        fe.PreviewMouseLeftButtonDown += (s, e) =>
        {
            press = new PressInfo(e.GetPosition(fe), e.OriginalSource);
            if (canGrab != null && !canGrab(e.OriginalSource)) { armed = false; return; }
            if (canGrabAt != null && !canGrabAt(press)) { armed = false; return; }
            armed = true;
            start = press.Position;
            // 每次按下重建定时器：匿名 Tick 无法退订，复用会堆积处理器
            timer?.Stop();
            timer = new DispatcherTimer { Interval = d };
            timer.Tick += (_, _) =>
            {
                timer!.Stop();
                if (!armed || Mouse.LeftButton != MouseButtonState.Pressed) return; // 恰好松手：当作点击放行
                armed = false;
                drag(press);
            };
            timer.Start();
        };
        fe.PreviewMouseMove += (s, e) =>
        {
            if (!armed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(fe);
            if (Math.Abs(p.X - start.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(p.Y - start.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                armed = false;   // 划动取消（滚动/挪手）
                timer?.Stop();
            }
        };
        fe.PreviewMouseLeftButtonUp += (s, e) => { armed = false; timer?.Stop(); };
    }
}
