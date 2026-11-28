using System;

namespace SideDesk.Services.Modules;

/// <summary>
/// 边车重启退避策略（ADR-0018 §5：Crashed → Backoff → Starting；连续失败 N 次 → CircuitOpen）。
/// **纯逻辑、无进程副作用**——决策与执行分离：本类只算"该不该重试、等多久"，
/// 进程操作在 <see cref="PomodoroModuleService"/>（可单测性是拆它的唯一理由）。
///
/// <para>口径与 ADR-0018 §6 轴二一致：Recoverable 失败走退避重试；不可恢复
/// （HandshakeRejected/ProtocolViolation）调用方应**立即熔断**，不走这里的延迟表。</para>
/// </summary>
public sealed class SidecarBackoffPolicy
{
    private readonly int _baseMs;
    private readonly int _maxMs;
    private readonly int _tripThreshold;

    public SidecarBackoffPolicy(int baseMs = 1000, int maxMs = 30000, int tripThreshold = 5)
    {
        if (baseMs <= 0 || maxMs < baseMs || tripThreshold < 1)
            throw new ArgumentOutOfRangeException(nameof(baseMs), "退避参数非法（base>0、max≥base、threshold≥1）");
        _baseMs = baseMs;
        _maxMs = maxMs;
        _tripThreshold = tripThreshold;
    }

    /// <summary>熔断阈值：连续失败达到该次数即 CircuitOpen（不再自动重试）。</summary>
    public int TripThreshold => _tripThreshold;

    /// <summary>第 <paramref name="attempt"/> 次失败（1 起）后的重试延迟：指数退避，封顶 maxMs。
    /// 1→base、2→2·base、3→4·base……超界取 max。</summary>
    public int NextDelayMs(int attempt)
    {
        if (attempt < 1) attempt = 1;
        // 位移而非 pow：attempt 很大时 long 溢出前先被 max 截断
        var delay = (long)_baseMs << Math.Min(attempt - 1, 30);
        return (int)Math.Min(delay, _maxMs);
    }

    /// <summary>连续失败 <paramref name="consecutiveFailures"/> 次是否应熔断。</summary>
    public bool ShouldTrip(int consecutiveFailures) => consecutiveFailures >= _tripThreshold;
}
