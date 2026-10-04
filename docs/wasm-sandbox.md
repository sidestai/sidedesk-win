# WASM 沙箱（不可信模块层）

> 规范源：ADR-0026。实现：`src/SideDesk/Services/Modules/WasmModuleHost.cs`。
> 本文是**模块作者与宿主实现共同认的契约**（ABI 形状、限额、失败分类），改这里必须同步改实现与 ADR。

## 1. 它补的是哪一层

三层隔离（ADR-0019 §6）里，这一层管**不可信**来源：

| 层 | 隔离手段 | 边界挡住什么 |
|---|---|---|
| 可信 | Sidecar 子进程（ADR-0018） | 宿主进程崩溃；挡不住恶意子进程读写用户目录/联网 |
| **不可信** | **WASM 沙箱（本文）** | 除声明能力外**一切**：模块只有线性内存，没有文件、网络、进程、注册表 |
| 纯展示 | 仅 schema，无代码 | 一切（没有代码） |

## 2. ABI `wasm-sandbox/v1`

两个方向**同一个信封**（与 Sidecar 的 JSON-RPC 2.0、HTML 桥的信封同形）：

```json
{ "v": 1, "id": "1", "method": "log.write", "params": { } }
{ "v": 1, "id": "1", "result": { } }
{ "v": 1, "id": "1", "error": { "code": 2001, "message": "capability_not_declared: …" } }
```

### 2.1 模块必须导出

| 导出 | 签名 | 说明 |
|---|---|---|
| `memory` | 内存 | 两方向的字节都在 guest 线性内存里 |
| `sideDesk_alloc` | `(i32 size) -> i32 ptr` | 分配器；失败返回 `0` |
| `sideDesk_invoke` | `(i32 inPtr, i32 inLen, i32 outPtr, i32 outCap) -> i32` | 宿主 → 模块的入口；返回写入 out 缓冲的字节数（负数 = 模块自报 ABI 违约） |

可选导出 `sideDesk_initialize()`（无参无返回）：实例化成功后立即调一次。

### 2.2 模块可导入（唯一的导入）

```wat
(import "sideDesk" "request" (func $req (param i32 i32 i32 i32) (result i32)))
```

语义与 `sideDesk_invoke` **完全对称**：模块把请求信封写进自己的内存，宿主把响应信封写回模块给的缓冲。
返回值是宿主写入的字节数。

导入缺席不是错误 —— 只做纯计算的模块可以不导入任何东西。

### 2.3 一次调用的时序

```
宿主                                   模块
 │  alloc(len) ───────────────────────▶ 返回 ptr
 │  写请求信封到 inPtr
 │  sideDesk_invoke(inPtr,inLen,outPtr,outCap)
 │                                     │ 需要能力时：
 │  ◀── sideDesk.request(...) ─────────┤ 写请求信封 → 宿主路由进 ModuleApiBus
 │  写响应信封到 outPtr ──────────────▶│ 自己解析
 │                                     │ 写最终响应信封到 outPtr
 │  ◀── 返回写入字节数 ────────────────┘
 │  读 outPtr..n 解析响应
```

## 3. 限额（全硬上限）

见 `WasmLimits`。默认：线性内存 64 MiB、表元素 10 000、实例 1、表 4、内存 1、栈 512 KiB。

**墙钟预算**：Wasmtime 48 的 `Store` 没有燃料 API，抢占只能走 **epoch**——
每 `TickMs`（默认 25ms）在有调用在飞时推一拍，调用前设好还剩几拍到期的 `SetEpochDeadline`。
所以

- 时间预算的分辨率就是 `TickMs`；
- 空闲沙箱不推 epoch（不烧 CPU）；
- 到期表现为 trap 码 `Interrupt`，归类 `BudgetExhausted`。

> ⚠️ **`SetEpochDeadline(0)` 不是"取消截止"**（Wasmtime 48.0.2 实测）：它与"从未设置过"同义，
> 都表示**已经到期**，下一次 epoch 检查立即 trap `Interrupt`。所以"不限时"的场合必须显式设一个
> 远未来的 tick 数（实现里是 `WasmModuleHost.NoDeadline`），且 **store 一创建就要设** —— 
> 否则连实例化都过不去。

引擎特性面刻意收窄（`WasmThreads`/`Gc`/`ReferenceTypes`/`SIMD` 全关，只留 `BulkMemory`）：
每关一个提案就少一片需要安全评审的面积。工具链若因缺提案无法产出模块，那是**改这里的理由**，
不是"顺手打开"的理由。

> ⚠️ **改旗标前先跑一次实例化**：Wasmtime 对**非法的旗标组合是 Rust panic，直接 abort 整个进程**
> —— 不是 `WasmtimeException`，`try/catch` 接不住，测试宿主会整片崩掉。
> 已知的一例：只关 `SIMD` 而不关 `RelaxedSIMD`（两者在 Wasmtime 内部耦合）
> 会 panic 在 `cannot disable the simd proposal but enable the relaxed simd proposal`。
> 所以这组旗标是**进程级的危险面**，改动必须配一次真跑的实例化。

## 4. 能力：三层同一套

模块 → 宿主的每一次能力请求都路由进 `ModuleApiBus`，即**与 Sidecar 层同一个实例、同一套三时刻判据**
（声明 → 授权 → 强制，ADR-0019 §2）、同一份审计。沙箱层自己**不实现任何能力**，
也不另设一套白名单——多一套判据就是多一个漂移点。

判别规则不变：请求的 `method` 必须被模块**声明**的能力族覆盖且模块**已授权**，
否则回 `2001 capability_not_declared` / `2002 capability_not_granted` 的 error 帧（不是异常）。

## 5. 失败分类（两轴，ADR-0026 §4）

| Kind | 触发 | Recoverable |
|---|---|---|
| `ModuleInvalid` | 不是合法 WASM（载入）/ 实例化被拒（缺导入、超限额） | 否 |
| `ExportMissing` | 缺 `memory` / `sideDesk_alloc` / `sideDesk_invoke` | 否 |
| `Trapped` | 执行期 trap：`unreachable`/越界/除零/栈溢出… | 否 |
| `BudgetExhausted` | epoch 截止（`Interrupt`）/ `OutOfFuel` | **是** |
| `AbiViolation` | 返回值或响应载荷不合约定（如回包超缓冲） | 否 |
| `CapabilityDenied` | 能力未声明/未授权（归类用；实际以 error 帧回模块） | 否 |

**硬规则 3 在沙箱里的样子**：trap 绝不退化成 `null`/空结果——调用方拿到的是异常。
沙箱里这条比 Sidecar 更要紧，因为模块 trap 后返回 null 会让调用方分不清"模块说没有"与"模块炸了"。

## 6. 不重启

trap 之后的实例状态不可信（可能停在半次写入上）。`WasmModuleHost` **不提供重启**：
要重试就丢弃实例、用同一份 `ModuleBytes` 建新的。这也让 `Dispose` 与执行中的调用天然互斥。

> **但宿主不因此自动作废实例**：trap 之后实例仍可被再次调用（边界失败不污染后续调用，
> `deadline` 已复位）。ADR-0026 §6 的"丢弃重建"是**给调用方的纪律**，不是宿主的状态迁移 ——
> 宿主自作主张报废会把调用方的取证与重试路径剪断。既有用例钉住这条语义。

## 7. 接线：统一运行时契约与运行时池（ADR-0027）

本层不是孤立的后端：它与可信 Sidecar 层**共用同一个运行时契约**（`IModuleRuntime`）与**同一个运行时池**
（`ModuleRuntimePool`）。沙箱宿主的实现方式：

| 契约成员 | 沙箱的实现 |
|---|---|
| `Tier` | `Untrusted` —— 池据此按不可信层配额（默认 4）记账 |
| `State` | `NotStarted → Starting`（实例化中）`→ Ready`；`Exited` 只在 `Dispose` 之后 |
| `StartAsync(budget)` | 把同步 `Start()` 移到线程池；**不兑现超时语义**（实例化不可安全中断，耗时由引擎限额界定） |
| `InvokeAsync` | **串行化**（`SemaphoreSlim`）：实例内可变状态是单线程的，Wasmtime 的 `Store`/`Instance` 也不保证线程安全（#291） |
| `EventReceived` | ABI v1 没有事件通道 → **永不触发**（保留是为了两层的事件面在类型上对称） |
| `Faulted` | 载入/实例化失败、trap、预算耗尽、ABI 违约都投影成 `ModuleRuntimeFault` 广播；**不改实例状态** |

经池取一个沙箱运行时（`Acquire` 会把授权种子、能力总线、失败审计一并接好）：

```csharp
var pool = ModuleRuntimePool.Current;
var runtime = pool.Acquire(new ModuleRuntimeSpec
{
    ModuleId = "my-untrusted-module",
    Tier = ModuleTrustTier.Untrusted,
    Create = () => WasmModuleHost.FromBytes("my-untrusted-module", wasmBytes, declaredCapabilities),
});
try { await runtime.StartAsync(); /* 调用经 runtime.InvokeAsync */ }
finally { pool.Release(runtime); }
```

**配额**：不可信层默认 4 个在飞实例。超限抛 `ModuleRuntimeQuotaException`（可恢复，带层/上限/在飞数）
—— 与边界失败同族，**不退化成空结果**。

## 8. 出网：不可信层按主机白名单（ADR-0028）

§4 说能力请求路由进与 Sidecar 层**同一个** `ModuleApiBus`，而该 Bus 里有 `http.fetch`（ADR-0023）——
于是「模块碰不到任何东西」需要一道**按层取值**的闸，否则不可信模块能出站，
而不可信模块的出站本身就是**数据外泄通道**（黑名单挡不住这个方向：攻击者的服务器是合规公网地址）。
闸在 `ModuleApiBus.InvokeAsync` 里，位置是"声明覆盖之后、派发之前"：

| 层 | `http.*` 的判据 |
|---|---|
| 可信（Sidecar） | 只走 ADR-0023（SSRF 黑名单 + 上限 + 审计） |
| **不可信（沙箱）** | 先过**逐主机白名单**（安装期授权），**再过** ADR-0023 的卫兵 —— 两层都过才出站 |

- 白名单为空 = `http.*` 恒拒（fail-closed），拒绝形态是 error 帧 **2009 `domain_not_authorized`**。
- 授权落在 `module-authorizations.json` 的 `httpDomains` 段（机器级、按用户、不进云同步）。
- 通配 `*.example.com` 覆盖子域、**不覆盖父域与他域**（与 TLS 通配一致）。
- **授权 UI 尚未落地**（与 ADR-0026 §5 的"分发与安装授权 UI"是同一件事）。在它落地前，
  不可信模块的出网能力实际为 0 —— 先有闸，再有放行。
