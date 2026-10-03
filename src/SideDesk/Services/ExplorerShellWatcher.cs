using System;
using System.Collections.Generic;
using System.Threading;

namespace SideDesk.Services;

/// <summary>
/// 系统 explorer（shell）状态可观测性：周期轮询任务栏窗口（Shell_TrayWnd）的存在性 + 响应性并跟踪 explorer PID，
/// 产出四类观测事件（任务栏消失 / 任务栏恢复（重启） / 挂起 / 挂起恢复，经 <see cref="ShellChanged"/> 广播）。
/// 背景：AppBar 注册表（ABM_NEW）由 explorer 进程托管——explorer 崩溃自动重启后旧注册随旧 shell 一起消失，
/// 工作区不再为本侧栏保留 band（最大化窗口盖住侧栏）；既有 ABN_POSCHANGED / 注册落定自查都以
/// 「shell 活着」为前提，死亡-重启场景没有触发入口。订阅方（AppBarWindow）收到 Restarted 重新注册
/// AppBar 并重处理 rect，收到 HangRecovered 重定位一次（挂起期间 rcWork 可能陈旧）。
/// 轮询跑线程池线程（SendMessageTimeout 探测跨进程 UI 线程，不可占主线程）；事件亦在线程池线程发出，订阅方自行切线程。
/// </summary>
public static class ExplorerShellWatcher
{
    /// <summary>shell 状态变化种类（Disappeared/HangDetected 仅观测留痕；Restarted/HangRecovered 驱动 rect 重处理）</summary>
    public enum ShellChangeKind
    {
        Disappeared,
        Restarted,
        HangDetected,
        HangRecovered,
    }

    /// <summary>shell 状态变化事件（线程池线程发出；订阅方自行 marshal 回 UI 线程）</summary>
    public static event Action<ShellChangeKind>? ShellChanged;

    /// <summary>轮询是否已启动</summary>
    public static bool IsRunning { get; private set; }

    /// <summary>任务栏窗口当前是否存在（false = explorer 死亡/重启中）</summary>
    public static bool ShellPresent { get; private set; } = true;

    /// <summary>任务栏窗口最近一次探测是否响应（false = 挂起嫌疑）</summary>
    public static bool ShellResponsive { get; private set; } = true;

    /// <summary>最近一次观测到的 explorer 进程 PID（0 = 尚未观测到）</summary>
    public static int ExplorerPid { get; private set; }

    /// <summary>轮询间隔：2s（观测时效与探测开销的平衡点）</summary>
    private const int PollIntervalMs = 2000;

    /// <summary>响应性探测超时上限：SMTO_ABORTIFHUNG 对挂起窗口立即 abort，正常窗口 WM_NULL 秒回</summary>
    private const uint ProbeTimeoutMs = 1500;

    /// <summary>挂起判定阈值：连续 2 次轮询（≈4s）无响应才判挂起，过滤忙/GC 的瞬时卡顿</summary>
    internal const int HangTicksThreshold = 2;

    private static Timer? _timer;
    private static ShellSnapshot _last = new(true, true, 0);
    private static int _hangTicks;
    private static readonly object Gate = new();

    /// <summary>启动轮询（幂等）</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (IsRunning) return;
            IsRunning = true;
            _timer = new Timer(_ => Poll(), null, PollIntervalMs, PollIntervalMs);
            Framework.RuntimeLog.Info("Shell", $"explorer watcher started (interval={PollIntervalMs}ms)");
        }
    }

    /// <summary>停止轮询（幂等；供测试与退出清理）</summary>
    public static void Stop()
    {
        lock (Gate)
        {
            if (!IsRunning) return;
            IsRunning = false;
            _timer?.Dispose();
            _timer = null;
            Framework.RuntimeLog.Info("Shell", "explorer watcher stopped");
        }
    }

    /// <summary>单次轮询：探测任务栏窗口存在/归属进程/响应性，喂状态机并广播事件</summary>
    private static void Poll()
    {
        try
        {
            var curr = Probe();
            ShellChangeKind[] kinds;
            lock (Gate)
            {
                kinds = Evaluate(_last, curr, _hangTicks, out _hangTicks);
                _last = curr;
                ShellPresent = curr.Present;
                ShellResponsive = curr.Responsive;
                if (curr.Pid != 0) ExplorerPid = curr.Pid;
            }
            foreach (var kind in kinds)
            {
                Log(kind, curr);
                ShellChanged?.Invoke(kind);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("Shell", $"explorer watch poll failed: {ex.Message}");
        }
    }

    /// <summary>Win32 探测：任务栏窗口 + 归属 PID + WM_NULL 响应性（SMTO_ABORTIFHUNG 对挂起窗口立即返回）</summary>
    private static ShellSnapshot Probe()
    {
        var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return new ShellSnapshot(false, false, 0);
        NativeMethods.GetWindowThreadProcessId(tray, out uint pid);
        var responsive = NativeMethods.SendMessageTimeout(
            tray, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.SMTO_ABORTIFHUNG, ProbeTimeoutMs, out _) != IntPtr.Zero;
        return new ShellSnapshot(true, responsive, (int)pid);
    }

    private static void Log(ShellChangeKind kind, ShellSnapshot curr)
    {
        switch (kind)
        {
            case ShellChangeKind.Disappeared:
                Framework.RuntimeLog.Warn("Shell", $"explorer taskbar disappeared (shell died or restarting), last pid={ExplorerPid}");
                break;
            case ShellChangeKind.Restarted:
                Framework.RuntimeLog.Info("Shell", $"explorer restarted, taskbar back with pid={curr.Pid}");
                break;
            case ShellChangeKind.HangDetected:
                Framework.RuntimeLog.Warn("Shell", $"explorer hang detected (Shell_TrayWnd unresponsive for {HangTicksThreshold} polls, pid={curr.Pid})");
                break;
            case ShellChangeKind.HangRecovered:
                Framework.RuntimeLog.Info("Shell", $"explorer recovered from hang (pid={curr.Pid})");
                break;
        }
    }

    /// <summary>单次轮询快照（纯数据，单测用）</summary>
    internal readonly record struct ShellSnapshot(bool Present, bool Responsive, int Pid);

    /// <summary>
    /// 状态机（纯函数，单测用）：由前后两次快照与挂起连续计数推导本轮观测事件与新连续计数。
    /// 规则：存在性翻转 = 消失/恢复重启；同在但 PID 变 = 重启（轮询间隔没抓到死亡窗口的补判）；
    /// 无响应连续计数达阈值 = 挂起；连续计数清零且恢复响应 = 挂起恢复。
    /// </summary>
    internal static ShellChangeKind[] Evaluate(ShellSnapshot prev, ShellSnapshot curr, int prevHangTicks, out int newHangTicks)
    {
        newHangTicks = curr.Present && !curr.Responsive ? prevHangTicks + 1 : 0;

        var events = new List<ShellChangeKind>(2);
        if (prev.Present && !curr.Present) events.Add(ShellChangeKind.Disappeared);
        else if (!prev.Present && curr.Present) events.Add(ShellChangeKind.Restarted);
        else if (prev.Present && curr.Present && prev.Pid != 0 && curr.Pid != 0 && prev.Pid != curr.Pid)
            events.Add(ShellChangeKind.Restarted);

        if (prevHangTicks < HangTicksThreshold && newHangTicks >= HangTicksThreshold)
            events.Add(ShellChangeKind.HangDetected);
        else if (prevHangTicks >= HangTicksThreshold && curr.Present && curr.Responsive)
            events.Add(ShellChangeKind.HangRecovered);

        return events.ToArray();
    }
}
