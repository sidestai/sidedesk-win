using System;
using System.Collections.Generic;

namespace SideDesk.Services.Modules;

/// <summary>
/// 边界失败的**统一轴一**（ADR-0027 §统一失败模型）：把两个后端各自的物理事实
/// （<see cref="SidecarFailureKind"/> 的进程边界 / <see cref="WasmFailureKind"/> 的沙箱边界）
/// 收敛成一份调用方可判别的种类表。
///
/// <para><b>为什么统一</b>：ADR-0018 §6 的两轴纪律对所有模块一样，但"轴一的取值"此前是两套
/// 互不认识的枚举。任何跨后端的代码（池的审计、降级态渲染、重试决策）都得先分辨"这是哪个后端"
/// 才能读种类 —— 那正是 ADR-0019 §6 要消灭的分支。统一后，种类是种类的名字，后端是后端的实现。</para>
///
/// <para><b>分布差异仍然诚实保留</b>：可恢复的取值在两个后端里不同（进程侧 4/6 可恢复，
/// 沙箱侧只有预算耗尽可恢复）—— 差异落在 <see cref="ModuleRuntimeFault.Recoverable"/> 上，
/// 不靠种类名字粉饰。</para>
/// </summary>
public enum ModuleFaultKind
{
    // ---------- 进程侧（Sidecar，ADR-0018 §6）----------
    /// <summary>进程起不来（exe 缺失 / 启动即崩）。</summary>
    SpawnFailed,
    /// <summary>initialize 在超时内没回包（冷启动慢，可能重试即过）。</summary>
    HandshakeTimeout,
    /// <summary>握手回包校验不过（协议版本 / 能力子集 / 缺字段）—— 确定性，重试无意义。</summary>
    HandshakeRejected,
    /// <summary>进程退出（含半路死亡：所有 pending 调用以此完成）。</summary>
    ProcessExited,
    /// <summary>协议破坏：到终点没有终态帧 / 未知 id 的响应 / 非 JSON 行。</summary>
    ProtocolViolation,
    /// <summary>单次调用超时。</summary>
    InvokeTimeout,

    // ---------- 沙箱侧（WASM，ADR-0026 §4）----------
    /// <summary>不是合法 WASM（载入 / 实例化被拒）。</summary>
    ModuleInvalid,
    /// <summary>缺必需导出（ABI 不符）。</summary>
    ExportMissing,
    /// <summary>沙箱内 trap（unreachable / 越界 / 除零 / 栈溢出）—— 同一输入必重现。</summary>
    Trapped,
    /// <summary>预算用尽（epoch 截止 / 燃料耗尽）—— 墙钟现象，负载高时可能重试即过。</summary>
    BudgetExhausted,
    /// <summary>ABI 违约（返回值或响应载荷不合约定）。</summary>
    AbiViolation,

    // ---------- 两层共有 ----------
    /// <summary>能力未声明 / 未授权（实际以 error 帧回模块；这里只做归类用）。</summary>
    CapabilityDenied,

    /// <summary>资源配额拒绝（池层）：同类运行时已达上限（ADR-0027 §超配与配额）。</summary>
    QuotaExceeded,
}

/// <summary>
/// 一次边界失败的**统一投影**（ADR-0027 §统一失败模型）：
/// <see cref="Kind"/> 是轴一（哪种失败），<see cref="Recoverable"/> 是轴二（值不值得退避重试），
/// 两者正交 —— 与 ADR-0018 §6 的两轴纪律逐字一致。
///
/// <para><see cref="Detail"/> 承载后端特有的取证：Sidecar 的 stderr 尾、沙箱的 trap 码名。
/// 投影**不丢取证**：跨后端统一的是"怎么读"，不是"丢掉了什么"。</para>
/// </summary>
public sealed record ModuleRuntimeFault(
    ModuleFaultKind Kind,
    bool Recoverable,
    string Message,
    string Detail = "")
{
    /// <summary>给日志/降级态用的一行摘要（Detail 非空时附在后半段）。</summary>
    public string Describe() => Detail.Length == 0
        ? $"{Kind}: {Message}"
        : $"{Kind}: {Message}\n{Detail}";
}

/// <summary>
/// 失败投影器（ADR-0027）：把两套后端异常读成同一条轴。
/// 调用方（池的审计、UI 降级态、重试决策）只依赖本类，不依赖具体后端 —— 这正是 ADR-0019 §6 的分支消除。
/// </summary>
public static class ModuleFault
{
    /// <summary>进程侧异常 → 统一轴。轴二原样透传（两端各自的默认映射已写在其异常类型上）。</summary>
    public static ModuleRuntimeFault From(ModuleSidecarException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return new ModuleRuntimeFault(MapSidecar(ex.Kind), ex.Recoverable, ex.Message, ex.StderrTail);
    }

    /// <summary>沙箱侧异常 → 统一轴。轴二原样透传；取证是 trap 码名。</summary>
    public static ModuleRuntimeFault From(ModuleSandboxException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return new ModuleRuntimeFault(MapSandbox(ex.Kind), ex.Recoverable, ex.Message, ex.TrapCode);
    }

    /// <summary>池的配额拒绝 → 统一轴。配额是**可恢复**的：别的实例释放后就能建。</summary>
    public static ModuleRuntimeFault From(ModuleRuntimeQuotaException ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return new ModuleRuntimeFault(ModuleFaultKind.QuotaExceeded, Recoverable: true,
            ex.Message, $"层={ex.Tier} 上限={ex.Limit} 在飞={ex.Live}");
    }

    /// <summary>任意异常 → 统一轴（未知类型按协议破坏处理：不可恢复，与 ADR-0018 §6 对
    /// ProtocolViolation 的处置一致 —— 不认识的东西不该被自动重试）。</summary>
    public static ModuleRuntimeFault From(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex switch
        {
            ModuleSidecarException s => From(s),
            ModuleSandboxException w => From(w),
            ModuleRuntimeQuotaException q => From(q),
            _ => new ModuleRuntimeFault(ModuleFaultKind.ProtocolViolation, false, ex.Message),
        };
    }

    /// <summary>轴一映射表（进程侧）。名字是**刻意的近同名**：两个枚举的重名项语义一致，
    /// 不同名的是各自物理事实特有的失败。</summary>
    private static ModuleFaultKind MapSidecar(SidecarFailureKind kind) => kind switch
    {
        SidecarFailureKind.SidecarSpawnFailed => ModuleFaultKind.SpawnFailed,
        SidecarFailureKind.HandshakeTimeout => ModuleFaultKind.HandshakeTimeout,
        SidecarFailureKind.HandshakeRejected => ModuleFaultKind.HandshakeRejected,
        SidecarFailureKind.Exited => ModuleFaultKind.ProcessExited,
        SidecarFailureKind.ProtocolViolation => ModuleFaultKind.ProtocolViolation,
        SidecarFailureKind.InvokeTimeout => ModuleFaultKind.InvokeTimeout,
        _ => ModuleFaultKind.ProtocolViolation,
    };

    /// <summary>轴一映射表（沙箱侧）。</summary>
    private static ModuleFaultKind MapSandbox(WasmFailureKind kind) => kind switch
    {
        WasmFailureKind.ModuleInvalid => ModuleFaultKind.ModuleInvalid,
        WasmFailureKind.ExportMissing => ModuleFaultKind.ExportMissing,
        WasmFailureKind.Trapped => ModuleFaultKind.Trapped,
        WasmFailureKind.BudgetExhausted => ModuleFaultKind.BudgetExhausted,
        WasmFailureKind.AbiViolation => ModuleFaultKind.AbiViolation,
        WasmFailureKind.CapabilityDenied => ModuleFaultKind.CapabilityDenied,
        _ => ModuleFaultKind.ProtocolViolation,
    };
}

/// <summary>
/// 池的配额拒绝（ADR-0027 §超配与配额）：同一信任层的在飞实例数已达上限。
/// 与边界失败同族 —— 它同样是"调用没到业务逻辑"，同样**不退化成一个空结果**（ADR-0018 §6 硬规则 3）。
/// </summary>
public sealed class ModuleRuntimeQuotaException : Exception
{
    /// <summary>被拒的信任层。</summary>
    public ModuleTrustTier Tier { get; }

    /// <summary>该层的实例上限（配额本身，不是当前数）。</summary>
    public int Limit { get; }

    /// <summary>拒绝时刻该层的在飞实例数。</summary>
    public int Live { get; }

    public ModuleRuntimeQuotaException(ModuleTrustTier tier, int limit, int live)
        : base($"配额拒绝：{tier} 层在飞实例 {live} 已达上限 {limit}（ADR-0027 §超配与配额）")
    {
        Tier = tier;
        Limit = limit;
        Live = live;
    }
}
