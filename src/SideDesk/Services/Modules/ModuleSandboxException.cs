using System;

namespace SideDesk.Services.Modules;

/// <summary>
/// 沙箱边界失败的种类（ADR-0026 §4 轴一）。业务失败不走这里 —— 那是回给模块的 error 帧；
/// 与 Sidecar 层（<see cref="SidecarFailureKind"/>）同一套两轴语义，但分布不同：
/// 沙箱里的执行环境完全受控，**确定性失败占压倒多数**，只有预算与宿主侧瞬时故障可重试。
/// </summary>
public enum WasmFailureKind
{
    /// <summary>不是合法 WASM（字节流校验失败 / WAT 解析失败）—— 载入期即检出。</summary>
    ModuleInvalid,
    /// <summary>缺必需导出（<c>sideDesk_alloc</c> / <c>sideDesk_invoke</c>）—— ABI 不符，确定性。</summary>
    ExportMissing,
    /// <summary>请求的能力未被模块声明，或模块未被授权（判据由 <see cref="ModuleApiBus"/> 回答，此处只做归类）。</summary>
    CapabilityDenied,
    /// <summary>沙箱内 trap：unreachable / 越界 / 除零 / 栈溢出 … —— 同一输入必重现。</summary>
    Trapped,
    /// <summary>预算用尽（epoch 截止 Interrupt / OutOfFuel）—— 预算按墙钟推进，机器繁忙时重试可能即过。</summary>
    BudgetExhausted,
    /// <summary>ABI 违约（返回值或响应载荷不合约定，例如回包超过模块给的缓冲）。</summary>
    AbiViolation,
}

/// <summary>
/// WASM 沙箱的边界失败（ADR-0026 §4）：与 <see cref="ModuleSidecarException"/> **同构**（Kind + Recoverable
/// 两轴 + 取证信息），但换掉的轴一是沙箱的物理事实，不是进程的。
///
/// <para><b>为什么不让 trap 退化成"空结果"</b>：ADR-0018 §6 硬规则 3 —— 空结果是业务决定，没有结果
/// 是边界失败。沙箱里这条更要紧：模块 trap 后若宿主返回 <c>null</c>，调用方无从分辨"模块说没有"
/// 与"模块炸了"。</para>
///
/// <para><b>轴二的诚实分布</b>：六类里只有 <see cref="WasmFailureKind.BudgetExhausted"/> 默认可恢复
/// （它是墙钟现象，负载高时同一调用可能重试即过）。<see cref="WasmFailureKind.Trapped"/> 刻意标为
/// 不可恢复 —— 确定性 bug 重启只会重复，熔断比退避更省钱（与 ADR-0018 §6 对 ProtocolViolation 的处置一致）。</para>
/// </summary>
public sealed class ModuleSandboxException : Exception
{
    public WasmFailureKind Kind { get; }

    /// <summary>轴二（与轴一正交）：是否值得退避后重试。默认映射见 <see cref="DefaultRecoverable"/>。</summary>
    public bool Recoverable { get; }

    /// <summary>Wasmtime 的 trap 码名（<see cref="WasmFailureKind.Trapped"/>/<see cref="WasmFailureKind.BudgetExhausted"/>
    /// 时非空）—— 运行日志里唯一能说明"炸在哪一类指令"的东西。</summary>
    public string TrapCode { get; }

    public ModuleSandboxException(WasmFailureKind kind, string message, bool recoverable, string trapCode = "")
        : base(message)
    {
        Kind = kind;
        Recoverable = recoverable;
        TrapCode = trapCode;
    }

    /// <summary>轴二的默认映射（ADR-0026 §4 表）。</summary>
    public static bool DefaultRecoverable(WasmFailureKind kind) => kind switch
    {
        WasmFailureKind.BudgetExhausted => true,   // 墙钟预算：负载高时可能重试即过
        _ => false,                                // 载入失败/缺导出/能力拒绝/trap/ABI 违约全是确定性的
    };
}
