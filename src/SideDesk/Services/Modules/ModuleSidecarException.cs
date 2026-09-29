using System;

namespace SideDesk.Services.Modules;

/// <summary>边界失败的种类（ADR-0018 §6 轴一）。业务失败不走这里 —— 那是 JSON-RPC error。</summary>
public enum SidecarFailureKind
{
    /// <summary>进程起不来（exe 缺失/启动即崩）。</summary>
    SidecarSpawnFailed,
    /// <summary>initialize 在超时内没回包。</summary>
    HandshakeTimeout,
    /// <summary>握手回包校验不过（协议版本不符/缺字段）—— 确定性，重试无意义。</summary>
    HandshakeRejected,
    /// <summary>进程退出（含半路死亡：pending 调用全部以此完成 —— 硬规则 2）。</summary>
    Exited,
    /// <summary>协议破坏：到终点没有终态帧 / 未知 id 的响应 / 非 JSON 行（stderr 除外）。</summary>
    ProtocolViolation,
    /// <summary>单次调用超时。</summary>
    InvokeTimeout,
}

/// <summary>
/// 边界失败（ADR-0018 §6）：调用**没到业务逻辑**或传输断了时，宿主合成的异常 ——
/// 绝不用"空结果/默认值"表达（硬规则 3：空结果是业务决定，没有结果是边界失败，两者永不混同）。
///
/// <para><see cref="Recoverable"/> 是轴二（与轴一正交）：Exited/Timeout/SpawnFailed → 退避后重启
/// 可能就好（true）；HandshakeRejected/ProtocolViolation 是确定性 bug，重启只会重复（false）→ 熔断。</para>
/// </summary>
public sealed class ModuleSidecarException : Exception
{
    public SidecarFailureKind Kind { get; }
    public bool Recoverable { get; }

    /// <summary>崩溃时 stderr 的末尾若干行（模块崩溃时唯一能说明原因的东西）。</summary>
    public string StderrTail { get; }

    public ModuleSidecarException(SidecarFailureKind kind, string message, bool recoverable,
        string stderrTail = "") : base(message)
    {
        Kind = kind;
        Recoverable = recoverable;
        StderrTail = stderrTail;
    }

    /// <summary>轴二的默认映射（ADR-0018 §6 表）。</summary>
    public static bool DefaultRecoverable(SidecarFailureKind kind) => kind switch
    {
        SidecarFailureKind.Exited => true,
        SidecarFailureKind.InvokeTimeout => true,
        SidecarFailureKind.SidecarSpawnFailed => true,
        SidecarFailureKind.HandshakeTimeout => true,      // 冷启动慢可能就好
        SidecarFailureKind.HandshakeRejected => false,    // 确定性：版本/形状不符
        SidecarFailureKind.ProtocolViolation => false,    // 确定性 bug，重启只会重复 → 熔断
        _ => false,
    };
}
