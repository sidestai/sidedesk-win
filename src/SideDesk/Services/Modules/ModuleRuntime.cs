using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块的信任层（ADR-0019 §6 的三层隔离里，**有代码的那两层**）。
/// 纯展示层（只有 schema、无代码）不产生运行时，故不在此枚举里。
///
/// <para><b>层是部署/信任属性，不是编程模型差异</b>（ADR-0019 §6）：能力 API 三层同一套，
/// 差别只在<em>隔离手段</em>——可信走 Sidecar 子进程（ADR-0018），不可信走 WASM 沙箱（ADR-0026）。
/// 把这条写进类型，是为了让宿主侧代码能按层决策（配额、审计、可用能力面），
/// 而不是靠"记得这个模块是谁"。</para>
/// </summary>
public enum ModuleTrustTier
{
    /// <summary>官方 / 已审计模块：Sidecar 子进程承载（ADR-0018）。进程边界挡的是"模块崩溃"。</summary>
    Trusted,

    /// <summary>不可信模块：WASM 沙箱承载（ADR-0026）。线性内存边界挡的是"模块作恶"。</summary>
    Untrusted,
}

/// <summary>
/// 模块运行时的状态机（ADR-0018 §5）。宿主据此决定：能不能调用、要不要重启、按钮该不该禁用。
///
/// <para>原 <c>SidecarState</c> 改名为本类型 —— 状态机是**所有后端共有的**，不是进程独有的；
/// 沙箱有自己的等价态（未启动 / 实例化中 / 就绪 / 已终结）。</para>
/// </summary>
public enum ModuleRuntimeState
{
    /// <summary>还没启动（沙箱是还没实例化）。</summary>
    NotStarted,
    /// <summary>正在启动（Sidecar 是 spawn + 握手；沙箱是实例化 + 接导入）。</summary>
    Starting,
    /// <summary>就绪，可以调用。</summary>
    Ready,
    /// <summary>已终结（进程退出 / 实例被丢弃）。终结后**不再复用**：重试要新建实例。</summary>
    Exited,
}

/// <summary>
/// 一个模块运行时的**统一契约**（ADR-0027）：宿主侧代码只认这个接口，不认后端。
///
/// <para><b>为什么要它</b>（DSec 的 libdsec 形态）：隔离手段有两种（Sidecar 子进程 / WASM 沙箱），
/// 但"拉起 → 调用 → 收事件 → 失败分类 → 释放"这套动作对调用方应当只有一种写法。
/// 没有这层时，两个宿主各有一套生命周期 API（<c>Start()</c> vs <c>StartAsync()</c>、
/// <c>IsStarted</c> vs <c>State</c>、<c>Exited</c> vs 无），调用方要预判自己拿的是哪一个 ——
/// ADR-0019 §6「三层同一套能力 API」就退化成了文档承诺而不是字面复用。</para>
///
/// <para><b>并发语义（契约的一部分，两个后端必须一致）</b>：<see cref="InvokeAsync"/> 是
/// **并发安全**的 —— 多个调用可以同时在飞，各自拿到自己的终态（与
/// <see cref="ModuleSidecarHost"/> 的 pending 表同语义）。沙箱后端内部串行化，
/// 但调用方不应依赖"一定串行"：那会让换成 Sidecar 后端时行为突变。</para>
/// </summary>
public interface IModuleRuntime : IDisposable
{
    /// <summary>模块 id（能力请求以此上报给 <see cref="ModuleApiBus"/>：授权与审计都按它记账）。</summary>
    string ModuleId { get; }

    /// <summary>信任层（决定隔离手段与配额口径）。</summary>
    ModuleTrustTier Tier { get; }

    /// <summary>当前状态（线程安全读）。</summary>
    ModuleRuntimeState State { get; }

    /// <summary>
    /// 模块声明消费的能力族（消费面）。判据不在这里 —— 授权与声明覆盖检查都在
    /// <see cref="ModuleApiBus"/> 一处（ADR-0019 §2），本属性只是把它报出来供审计用。
    /// </summary>
    IReadOnlyList<string> DeclaredCapabilities { get; }

    /// <summary>
    /// 宿主能力总线。与 <see cref="ModuleApiBus.Default"/> 同一个实例时，
    /// 沙箱层与 Sidecar 层就是**同一套三时刻判据、同一份审计**（ADR-0026 §3.3）。
    /// null = 未接总线（能力请求一律拒绝，fail-closed）。
    /// </summary>
    ModuleApiBus? ApiBus { get; set; }

    /// <summary>
    /// 启动并进入 <see cref="ModuleRuntimeState.Ready"/>。失败抛边界失败异常
    /// （<see cref="ModuleSidecarException"/> / <see cref="ModuleSandboxException"/>），
    /// 并把终态投影到 <see cref="Faulted"/>。
    /// </summary>
    /// <param name="handshakeTimeoutMs">启动预算。Sidecar 是握手超时；沙箱后端**不兑现超时语义**
    /// （实例化同步且不可安全中断，耗时由引擎限额界定）—— 见 <c>WasmModuleHost.StartAsync</c> 的说明。
    /// 契约上它只是"启动预算"的建议值，不保证每个后端都能精确执行。</param>
    Task StartAsync(int handshakeTimeoutMs = 5000);

    /// <summary>
    /// 调用一个模块方法。成功回 <see cref="ModuleReply"/>；模块回 error 是**业务失败**
    /// （<see cref="ModuleReply.IsError"/>），边界失败抛异常 —— 两者永不混同（ADR-0018 §6 硬规则 3）。
    /// </summary>
    Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10_000);

    /// <summary>
    /// 模块上行事件（通知帧）。**后台线程触发**，订阅方负责切 UI 线程。
    /// 沙箱后端当前无事件通道（ABI v1 只有请求/响应），事件永不触发 —— 这是 ABI 的缺口不是实现疏漏。
    /// </summary>
    event Action<string, JsonElement?>? EventReceived;

    /// <summary>
    /// 模块声明自己提供的命令集（ADR-0031 P2：通知帧 <c>commands.declare</c>，握手后任意时刻可整集重声明）。
    /// **后台线程触发**（帧泵）；订阅方（ModuleCommandRouter）负责登记命令总线。
    ///
    /// <para><b>默认实现是空事件</b>：无上行通道的后端（WASM，ABI v1）零成本满足契约——
    /// 「永不触发」与 <see cref="EventReceived"/> 的沙箱缺口同性质，缺口记录在案而非各处补样板。
    /// 有上行通道的后端（Sidecar）以自有 public event 覆盖。</para>
    /// </summary>
    event Action<IReadOnlyList<ModuleCommandDecl>>? CommandsDeclared
    {
        add { }
        remove { }
    }

    /// <summary>
    /// 模块下发的 UI 声明（模块 UI 通道：通知帧 <c>ui.declare</c>，params.yaml = <c>sideui/v1</c> 文本）。
    /// **后台线程触发**；订阅方（UI 层）负责白名单校验与渲染——服务层只透传文本，不反向依赖 UI。
    ///
    /// <para>与 <see cref="CommandsDeclared"/> 同款的默认空实现：无上行通道的后端（WASM，ABI v1）
    /// 零成本满足契约；有上行通道的后端（Sidecar）以自有 public event 覆盖。</para>
    /// </summary>
    event Action<string>? UiDeclared
    {
        add { }
        remove { }
    }

    /// <summary>
    /// 边界失败的**统一投影**（轴一：<see cref="ModuleRuntimeFault.Kind"/>；轴二：<see cref="ModuleRuntimeFault.Recoverable"/>）。
    /// 与 <see cref="InvokeAsync"/> 抛的异常是同一个事实的两种消费方式：异常给调用点，
    /// 本事件给**关心所有运行时**的观察者（池的审计、降级态渲染）。
    /// 订阅者抛异常只记日志，不影响运行时自身。
    /// </summary>
    event Action<ModuleRuntimeFault>? Faulted;
}

/// <summary>
/// 一条模块命令声明（ADR-0031 P2，commands.declare 通知帧的解析形状）：
/// Name 为短名（总线拼全名 moduleId.name）、ParamsSchema 为 JSON Schema 子集（可空）。
/// </summary>
public sealed record ModuleCommandDecl(string Name, string Description, JsonElement? ParamsSchema = null);

/// <summary>
/// 启动一个模块运行时所需的**全部声明**（ADR-0027 §分层可组合环境）：
/// 身份（<see cref="ModuleId"/>）+ 信任层（<see cref="Tier"/>）+ 构造方式（<see cref="Create"/>）
/// + 启动期声明（授权种子、能力校验开关、超时）。
///
/// <para>把"怎么隔离一个人"和"隔离谁"分开：<see cref="ModuleRuntimePool"/> 只认本记录，
/// 对后端一无所知 —— 换后端（Sidecar ↔ 沙箱）不需要改池，也不需要改调用方。</para>
///
/// <para><b>授权种子</b>（<see cref="SeedGrantFamilies"/>）：v1 的信任口径是"随包官方模块缺省授予"
/// （ADR-0019 §6）。第三方模块留空 = 不种子 = <c>undecided</c> = 运行时恒拒（fail-closed）。</para>
/// </summary>
public sealed record ModuleRuntimeSpec
{
    /// <summary>模块 id（kebab，全局唯一，ADR-0019 §4）。</summary>
    public required string ModuleId { get; init; }

    /// <summary>信任层 —— 池据此配额、据此刻画审计。</summary>
    public required ModuleTrustTier Tier { get; init; }

    /// <summary>构造运行时实例的工厂。**每次 <c>Acquire</c> 调用一次**（不做实例复用：
    /// 终结后的实例不可信，ADR-0026 §6；复用同一实例只能靠调用方持有它）。</summary>
    public required Func<IModuleRuntime> Create { get; init; }

    /// <summary>
    /// 官方随包模块的授权种子（能力族）。**null = 不种子**（第三方模块：授权从未决起步 =
    /// 运行时恒拒，fail-closed）；**显式给出（哪怕空集）** = 随包官方模块，种成"已授权"
    /// —— 判据是 null 与否，不是空不空：官方随包模块可能声明**空**能力族。
    /// </summary>
    public IReadOnlyList<string>? SeedGrantFamilies { get; init; }

    /// <summary>
    /// 是否在握手期做能力子集校验（ADR-0019 §2 握手时刻）。默认 true；
    /// 测试夹具（假模块声明空集）也走同一条路 —— 不校验的开关只给"故意要违约"的用例。
    /// </summary>
    public bool ValidateCapabilities { get; init; } = true;

    /// <summary>启动预算（默认 5s 握手 / 实例化）。</summary>
    public int HandshakeTimeoutMs { get; init; } = 5000;

    /// <summary>单次调用预算（默认 10s）。</summary>
    public int InvokeTimeoutMs { get; init; } = 10_000;
}
