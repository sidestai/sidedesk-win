using System;

namespace SideDesk.Services.Modules;

/// <summary>
/// DSH 模块边车的状态快照（contracts/dsh/v1 的 dshState 投影 + 宿主侧连接状态）。
/// **可变对象**：服务在锁内就地更新，UI（DshSource）在 Changed 重求值时读取。
/// 与 PomodoroSnapshot 同形，但无周期帧——状态只在 scan/open 落点后跃迁。
/// </summary>
public sealed class DshSnapshot
{
    /// <summary>边车 Ready 且首次 scan 已落点（在此之前 UI 走降级态）。</summary>
    public volatile bool Ready;

    /// <summary>边界失败后的降级原因（人类可读，含 stderr 尾随）；null = 无故障。</summary>
    public volatile string? Failure;

    /// <summary>DSH 实况：not_installed / stopped / running（contracts/dsh/v1 三态）。</summary>
    public string State = "not_installed";

    /// <summary>最近一帧的补充说明（如"已发送 dsh://open"）；null = 无。</summary>
    public string? Detail;
}
