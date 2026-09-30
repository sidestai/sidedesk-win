using System;

namespace SideDesk.Services.Modules;

/// <summary>
/// 番茄钟边车的状态快照（contracts/pomodoro/v1 的 State 投影 + 宿主侧连接状态）。
/// **可变对象**：服务在锁内就地更新，UI（PomodoroTimerNode / PomodoroSource）在
/// Changed 重求值时读取 —— 不做每秒分配新对象的包装。
/// </summary>
public sealed class PomodoroSnapshot
{
    /// <summary>边车 Ready 且现场已重放（在此之前 UI 走降级态）。</summary>
    public volatile bool Ready;

    /// <summary>边界失败后的降级原因（人类可读，含 stderr 尾随）；null = 无故障。</summary>
    public volatile string? Failure;

    public string Mode = "Work";
    public bool IsRunning;
    public double RemainingSeconds = 25 * 60;
    public double TotalSeconds = 25 * 60;
    public int CompletedCount;
    public string CompletedDate = "";
}
