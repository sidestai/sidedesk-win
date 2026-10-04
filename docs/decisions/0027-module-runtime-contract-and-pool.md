# ADR-0027：模块运行时统一契约与运行时池——沙箱层的接线

- **状态**：已落地（`Services/Modules/ModuleRuntime.cs` + `ModuleFault.cs` + `ModuleRuntimePool.cs`；
  两个宿主实现契约，两个随包模块改由池取运行时）
- **日期**：2026-10-04
- **关联**：issue #286（不可信层立项）、#291（沙箱并发与启动泄漏）、#290（注册表误登记）；
  ADR-0018（Sidecar 运行时）、ADR-0019 §6（三层同一套能力 API）、ADR-0025（组合根）、
  ADR-0026（WASM 沙箱，本 ADR 给它接线）、ADR-0023（http 能力安全）
- **参考**：DeepSeek DSec（Elastic Compute）——本 ADR 的形态取自它的两条已公开做法：
  **多后端共一个 SDK 接口**（libdsec 下 FnCall / Container / MicroVM / Full VM 对训练框架是同一个接口）
  与 **按层配额 + 回收的资源记账**。

## 1. 背景

ADR-0026 把沙箱层建起来了，ADR-0019 §6 也早就写明「三层共用同一套能力 API」。但落地后有两个缺口：

### 缺口一：两个后端有两套生命周期 API

| | `ModuleSidecarHost` | `WasmModuleHost` |
|---|---|---|
| 启动 | `Task StartAsync(int)` | `void Start()` |
| 状态 | `SidecarState State` | `bool IsStarted` |
| 退出/故障 | `event Action<int> Exited` | 只有异常 |
| 事件 | `EventReceived` | 无 |
| 失败类型 | `ModuleSidecarException` / `SidecarFailureKind` | `ModuleSandboxException` / `WasmFailureKind` |

「三层同一套能力 API」在**能力面**已兑现（两层共用 `ModuleApiBus`），但在**运行时面**没有：
调用方要预判自己拿的是哪个后端才能写代码。ADR-0026 §后果 3 把它记为"零消费者"的直接代价 ——
第一个消费者一定会要求统一。

### 缺口二：没有人知道"现在有几个模块运行时活着"

两个宿主各自能建实例，但全库没有一处做**全局记账**：N 张卡片就是 N 个常驻进程，
沙箱的引擎 + 线性内存在进程内也没有总额控制。资源边界只存在于单个实例内部。

## 2. 决策

### 2.1 统一运行时契约：`IModuleRuntime`（层是属性，不是分支）

```csharp
public interface IModuleRuntime : IDisposable
{
    string ModuleId { get; }
    ModuleTrustTier Tier { get; }               // Trusted / Untrusted
    ModuleRuntimeState State { get; }           // NotStarted / Starting / Ready / Exited
    IReadOnlyList<string> DeclaredCapabilities { get; }
    ModuleApiBus? ApiBus { get; set; }
    Task StartAsync(int handshakeTimeoutMs = 5000);
    Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10_000);
    event Action<string, JsonElement?>? EventReceived;
    event Action<ModuleRuntimeFault>? Faulted;
}
```

**`SidecarState` 更名为 `ModuleRuntimeState`** —— 状态机是所有后端共有的，不是进程独有的。

**并发语义写进契约**：`InvokeAsync` 并发安全（与 Sidecar 的 pending 表同语义）。
沙箱后端内部把调用**串行化**（见 §2.6），但调用方**不得依赖串行**：换成 Sidecar 后端后
同一段代码会变成真并发 —— 这正是"各后端共一个契约"的意义。

### 2.2 统一失败轴：`ModuleRuntimeFault`（轴一收敛，轴二的分布差异如实保留）

`ModuleFaultKind` 是 `SidecarFailureKind` 与 `WasmFailureKind` 的**并集**，`ModuleFault.From(...)`
做投影。轴二（`Recoverable`）**不做任何拉平**：进程侧 4/6 可恢复、沙箱侧只有预算耗尽可恢复，
这个差异是物理事实（ADR-0026 §4 已诚实登记），靠投影保留，不靠种类名粉饰。

`Detail` 承载后端特有取证（Sidecar 的 stderr 尾 / 沙箱的 trap 码名）—— 统一的是"怎么读"，不是"丢掉了什么"。

### 2.3 `ModuleRuntimeSpec`：分层可组合环境

一次启动所需的**全部声明**收成一条记录：身份（`ModuleId`）+ 信任层（`Tier`）+
构造方式（`Create`）+ 启动期声明（授权种子、能力校验开关、超时）。

判据的分工因此变得可读：**池只认 spec，对后端一无所知** —— 换后端不改池、不改调用方。

> ⚠️ `SeedGrantFamilies` 的判据是 **null 与否，不是空不空**。`dsh` 声明的能力族本来就是空集
> （不消费任何宿主能力），用"非空才种子"会把它漏掉 —— 而漏掉的后果是它运行时恒拒（fail-closed）。

### 2.4 `ModuleRuntimePool`：唯一在飞记账处

- **配额**：按层分别给上限（可信 32 / 不可信 4）。超限抛 `ModuleRuntimeQuotaException`（可恢复）——
  与边界失败同族，**不退化成"返回 null 让调用方自己判断"**（ADR-0018 §6 硬规则 3）。
  配额检查用"先占位再检查"，否则并发 `Acquire` 会一起看到"还差一个"而同时通过。
- **审计**：`FaultObserved` 事件 + RuntimeLog，故障带统一轴。
- **统一释放**：`Release` 幂等；进程退出/测试隔离走 `Dispose`。
- **不做实例复用**：终结后的实例不可信（ADR-0026 §6），池只做"建 → 用 → 释放"。
  这与 DSec 的"回收"同位 —— 回收的是**资源**，不是把用脏的沙箱洗干净再用。

**接线收在一处**：授权种子、能力总线挂载、握手期能力校验（此前在两个模块服务里**逐字重复**，
ADR-0019 §5「同判据两实现」）、失败投影订阅，全部在 `Wire` 里做一次。

### 2.5 接线：真实消费者

`DshModuleService` 与 `PomodoroModuleService` 从 `new ModuleSidecarHost(...)` 改为
`pool.Acquire<ModuleSidecarHost>(spec)`，`Dispose`/`ShutdownKeepSnapshot` 改为 `Release`。
**这是本 ADR 与 ADR-0026 的关键区别**：沙箱层不再是零消费者 —— 统一契约由两个在产的随包模块
日常行走，而不是被测试单独喂养。

`AppBootstrap`（ADR-0025 的唯一装配处）登记池；消费方经 `ModuleRuntimePool.Current`
取用（优先组合根，未登记回落进程级默认 —— 测试宿主不装配容器）。池是**进程级独占资源**，
与 `ModuleApiBus.Default` 同性质，不是"可替换的实现"。

### 2.6 沙箱侧并发语义：串行化（#291）

`WasmModuleHost` 此前用 `Task.Run(() => InvokeCore(...))` 直接暴露并发，而 `InvokeCore` 操作
**每实例共享的可变状态**（`Store` 的 epoch 截止、在飞标志、内存句柄、请求序号），
且 Wasmtime 的 `Store`/`Instance` 本就不保证线程安全 —— 并发调用会互相破坏预算保护。
现在加 `SemaphoreSlim` 串行闸，并把语义写进契约（§2.1）。

同一批修掉的还有 #291 的另一半：`Start()` 失败路径只复位 `_started`，**不释放局部
`Store`/`Linker`** —— 而 ADR-0026 §6 规定"重建是唯一的重试方式"，这条路径会被反复走。
现在由 `RollbackFailedStart` 收尾。

**一处刻意的不做**：沙箱**不因 trap 自动作废实例**。ADR-0026 §6 要求"丢弃实例重建"，
但那是**调用方的纪律**；宿主自动报废会剪断调用方的取证与重试路径 —— 既有用例
`WasmModuleHostTests.trap_归类Trapped_且实例不因此失效` 明确钉住"边界失败不污染后续调用：
deadline 已复位，第二次调用照常"。本 ADR 保留该语义，只加广播（`Faulted`），不加状态迁移。

### 2.7 与 DSec 的对应

| DSec 的做法 | 本 ADR 的对应物 | 差异（如实登记） |
|---|---|---|
| libdsec：多后端一个 SDK 接口 | `IModuleRuntime` 一个契约覆盖 Sidecar / WASM | 后端只有 2 个，不是 4 个 |
| 统一失败模型 | `ModuleRuntimeFault` 统一轴一 | 轴二按后端如实分布，不拉平 |
| 分层可组合环境（基础镜像/工作区/工具包） | `ModuleRuntimeSpec`（身份 × 层 × 工厂 × 启动声明） | 没有镜像分发，只有声明组合 |
| 资源超配 + 共享回收 + 按层配额 | `ModuleRuntimePool`（配额/记账/统一释放） | 单机桌面尺度：没有跨机调度、没有超配（配额是硬上限） |
| 可观测性优先 | `FaultObserved` + 池审计日志 | v1 只到 RuntimeLog 与事件，无独立仪表盘 |

## 3. 后果

**利好**
- 「三层同一套能力 API」从**能力面**扩到**运行时面**：调用方不再预判后端。
- 全库第一次有"几个模块运行时活着"的答案（配额 + 记账），资源边界从"每实例内"升级到"全局"。
- 握手期能力校验与授权种子这两段逐字重复的接线收敛到一处。
- 沙箱的并发与启动泄漏（#291）在接线过程里被迫显形并被修掉 —— 这是"真接线"压出来的收益。

**代价与边界**
1. **多一层间接**：`pool.Acquire(spec)` 取代 `new Host(...)`。找不到池、配额被拒都是运行时错误
   而不是编译错误；对策是拒绝时抛带名字的异常（`ModuleRuntimeQuotaException` 带层/上限/在飞数）。
2. **池是进程级单点**：`ModuleRuntimePool.Current` 回落链（容器 → `Active` → `Default`）是
   ADR-0025 的例外（与 `ModuleApiBus.Default` 同一例外），理由写在 `Current` 的注释里。
3. **没有空闲回收定时器**：卡片侧的"面板不可见即撤退"已经承担了回收（ADR-0018 §5），
   池只做记账与显式释放。TTL 扫描留到真有长驻无人管的运行时再加 —— 与 ADR-0017 §5 同一条立场。
4. **不可信层仍是零运行时消费者**：配额与审计对不可信层的意义要等第一个真实第三方模块才被检验。
   本 ADR 能担保的是**机制已在**（有测试），不是**负载已验证**。

## 4. 未决 / 延后

- **空闲回收（TTL）与预热**：是否需要池级定时扫描 → 等出现"没有卡片管着的运行时"再定。
- **沙箱内 `http.*` 的姿势** → issue #292（本 ADR 不动它：两层共用 Bus 是 ADR-0026 §3.3 的既有决定）。
- **`contracts/<module>/v1` 如何服务 WASM 目标** → ADR-0026 §5 未决，等第一个真实模块。
- **池的指标外化**（Prometheus / 诊断页）→ 现在只有 RuntimeLog 与 `FaultObserved` 事件。
