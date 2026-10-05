# ADR-0018：模块 Sidecar 运行时——NDJSON 上的 JSON-RPC 2.0、能力总线与失败分类

- 日期：2026-09-28
- 状态：**已落地**（P3 交付：`Services/Modules/ModuleSidecarHost` + 能力总线 `ModuleApiBus` + 失败分类/退避熔断 `SidecarBackoffPolicy`；番茄钟与 DSH 两个模块已接入，契约见 ADR-0020）。
  原「另立项」的 WASM 沙箱已由 ADR-0026/ADR-0027 落地（统一契约 `IModuleRuntime` + 运行时池 `ModuleRuntimePool`）
- 关联：issue #136；ADR-0013（契约边界与边车生命周期）、ADR-0017（声明式 UI）、ADR-0019（能力白名单与分层隔离）、ADR-0020（契约单一事实源）
- **扩展** ADR-0013（把进程边界纪律从"宿主 ↔ 自己的 TS 边车"推广到"宿主 ↔ N 个可插拔模块"）
- **取代** ADR-0013 §2 的**端口快照**机制（stdio 形态下端口整类消失 —— 见「与既有 gateway 边车的关系」）

## 背景

用户要求"每个后台模块用 CLI 封装"。**"CLI"这个说法不准确**：传统 CLI 是"执行一次 → 返回 → 退出"，
而模块后端需要**长驻状态**（番茄钟的计时、便签的编辑器会话）。正确形态是**Sidecar 进程 + 受控 API**。
本 ADR 定它的运行时契约。

### 可抄的三处先例（都已存在，不是设想）

| 先例 | 位置 | 抄什么 |
|---|---|---|
| Job Object 回收 | `Services/AgentGateway/SidecarReaper.cs` | `KILL_ON_JOB_CLOSE`：宿主崩溃/被强杀，内核连带回收模块及其子进程 |
| 失败两分 + 探活双检 | `AgentGatewayClient.EnsureSidecarAsync` `:178-220` | "环境不支持"（node/入口缺失，`:191` 置**永久闩**）vs"探活超时"（`:215-217` 杀孤儿、**不置闩**、允许重试） |
| 能力白名单雏形 | `Services/Plugins/HtmlPluginHost.cs` | JS 侧只暴露 3 个方法（`getConfig`/`setConfig`/`openUrl`）；信封 `{v:1,id,method,params}` **已是 JSON-RPC 形状**；`switch (method)` 默认拒绝 |

### 必须补的三处缺口（也已存在）

**① 没有"边界失败 vs 业务失败"的区分** —— 这个约定全库不存在。

**② 现有边车**没有终态记账 —— 这是本 ADR 最直接的动因，且**比我动笔前记的更宽**：

我原先记为"SSE 的 `event: end` 结果体被整行丢弃"。写本 ADR 时逐行核对源码，**该描述不准确**；
真实形态是 `AgentGatewayClient.DispatchAsync` `:323-345`：

- 循环在流结束（`line == null`）时 `break`（`:326`），随即**无条件 `return mode`**（`:345`）——
  "非 null 即成功"是默认值。
- 终态事件 `done`/`failed`/`cancelled` 只喂给 `NotifyEvent`（`:369-377`）做**人话通知**，
  **完全不参与返回值**。
- ⇒ **边车在任务中途死亡 = 流关闭 = 返回成功。**
- 且 `:340` 的 `catch { /* 非事件行忽略 */ }` 把畸形帧静默吞掉；`kind` 不在白名单的帧在 `:341` 被 `continue` 掉。

**缺口不是"丢了一个字段"，是"根本没有终态记账"** —— 与丢字段相比，前者是设计缺失。

**③ 无重连 / 退避 / 监督重启 / 熔断**（EADDRINUSE 一类问题也无人管 —— 但见下：本 ADR 让它们消失）。

## 决策

### 1. 传输：stdio 上的 NDJSON，JSON-RPC 2.0

- 下行 `invoke(method, params)`，上行 `event(topic, payload)`；一帧一行 JSON。
- **不用 HTTP / 端口 / SSE**（与现有 gateway 边车不同，理由见末节）。
- **stderr 专供诊断**，永不承载协议。宿主把模块 stderr 末 N 行保留为环形缓冲 ——
  模块崩溃时的 `Exited(exitCode, stderrTail)` 要能把它交给用户/日志。

### 2. stdout 是协议独占资源（.NET 真实陷阱）

任何库往 stdout 打一行非 JSON 就污染协议，且症状是"某次调用莫名超时"，离现场很远。
做法：模块启动时把 `Console.Out` 重定向到 stderr，**协议写入器持有 `Console.OpenStandardOutput()` 的原始流**。

⚠️ **列为待实测确认**：多线程/异步日志下是否全程干净。验收物是一个"故意 `Console.WriteLine` 也不污染协议"的单测。
**未验证前不得宣称这条已解决。**

### 3. `initialize` 握手 + 能力子集校验

模块启动后第一帧必须是 `initialize`，携带：模块 id、协议版本、模块**声明**的能力、
提供的能力（`provides`）、以及（P3 起）i18n 键前缀。宿主回 `initialize` 的 result：接受，
或 `HandshakeRejected(reason)`。

宿主在握手时强制 **实际调用的能力 ⊆ 声明的能力**，越界回 `capability_not_declared`。
能力注册表本身、安装期授权、三层隔离（可信 Sidecar / 不可信 WASM / 纯展示 schema）
属 **ADR-0019**，本 ADR 只定"握手是校验点"。

**"离线查仓库里的、运行时查装进来的"**：仓库内的清单由静态门禁查（`check-module-manifest.ps1`，
见 ADR-0019），第三方模块**不进仓库、静态门禁够不着**，故安装/握手时必须由宿主用**同一份判据**再查一遍。
这条分工写进 ADR-0019，此处记接口。

### 4. API Bus：单点路由，模块之间不直连

模块**互不通信**。"插件可横向调用"这个诉求由**能力**承载，不由点对点 IPC 承载：

| 读法 | 形态 | 判断 |
|---|---|---|
| A 直接调 B | B 监听端口给 A 连 | ❌ **打穿能力边界**：A 可让 B 代做 A 无权做的事 —— 正是 LayerX「桌面扩展 MCP 链式调用 → 零点击 RCE」的形态 |
| **基础模块 = 宿主能力提供者**（选它） | 宿主把 `log.*` / `store.*` / `http.*` / `test.*` 注册为能力；插件按"声明 + 授权"经 Bus 调用 | ✅ 审计面仍在宿主（`check-registry` 的注册表就是审计面），复用单元是**能力** |
| A 把能力提供给 B | A 在清单 `provides: [...]`，宿主做中介与授权 | ✅ 可做，**必须经宿主路由**，消费方仍需被授予该能力 |

交付物是 **宿主能力 + 一份插件 SDK**（能力清单 + 项目模板 + 测试夹具 + 日志适配器），
让开发者的起点从"搭一套工程基础"变成"只写交互与业务"。SDK 形状**留到 P3**（能力 API 定型时一并做，否则跟着返工）。

### 5. 生命周期：懒激活、空闲退出、退避重启、熔断

状态机：`NotStarted → Starting(握手) → Ready → Idle(空闲计时) → Exited`，
异常路径 `Crashed → Backoff → Starting`，连续失败 N 次 → `CircuitOpen`（熔断：不再自动重启，
UI 进降级态并给"手动重试"出口）。

**懒激活**：菜单/tab **只读清单渲染**（不实例化模块、不加载 YAML）；首次进入可视区才
`LoadYaml + spawn sidecar`。
**与预热的取舍**（必须分档，否则互相抵消）：`Services/UiWarmup` 已有 Tier 0/1/2 分级预热
（便签预览把 629–1046ms 提前到"刚看到列表"）。**最高频 1–2 个面板保留预热，其余懒激活**；
落点直接复用 `UiWarmup` 的分级结构，不另起一套。

**折叠即挂起**：`IsVisibleChanged` / `VisibilityChanged` / `OnVisibilityChanged` 全库**零命中** ——
这是**新建**，不是照抄。（`ModuleControl.IsLoaded` 是 WPF 的 Loaded 事件，**不是可见性**，别认错。）
不可见 → 退订 topic → Sidecar 空闲退出 → **保留最后快照以瞬恢复**。
**"面板挂起 → Sidecar 空闲退出"才是进程隔离省资源的兑现处**；不挂起就只是把 N 个模块变成 N 个常驻进程。

内存/句柄回收参考已有的 `TryUnloadOrphanPlugin`（ALC 卸载范式）。

### 6. 失败分类：两轴 + 三条硬规则（本 ADR 的核心）

**轴一：边界失败 vs 业务失败**

|  | **边界失败** | **业务失败** |
|---|---|---|
| 定义 | 调用**没到业务逻辑**，或传输断了 | 跑了并失败 |
| 形态 | **宿主合成**，不走 JSON-RPC 响应 | JSON-RPC `error` |
| 种类 | `SidecarSpawnFailed` / `HandshakeTimeout` / `HandshakeRejected(reason)` / `Exited(exitCode, stderrTail)` / `ProtocolViolation(line)` / `Timeout(requestId)` / `Backpressure(queueDepth)` | 码段：`-32768..-32000` 保留 / `1000–1999` 领域 / `2000–2999` 能力 |
| 宿主类型 | `SidecarUnavailableException { Kind, Recoverable }` | `ModuleErrorException { Code, Kind, Retryable, UserMessage }` |
| UI | **整卡降级态**：陈旧数据徽标 + 原因 + 重试。**绝不显示伪造的空值/零值** | 卡片保持正常态，**只在出错的节点/动作上**内联显示 |

`error.data` 三个约定：`kind` 机器可读、`retryable` 布尔、
**`userMessage` 是 `@key` 而非中文** —— 模块作者不必碰 13 部词典，也不会因为写错语言让 `check-i18n` 失守。

**轴二：`Recoverable` vs 不可恢复**（与轴一正交，宿主据此决定是否自动重启）

| 失败 | Recoverable | 理由 |
|---|---|---|
| `Exited` / `Timeout` / `Backpressure` / `SidecarSpawnFailed` | ✅ | 退避后重启可能就好 |
| `HandshakeRejected` | ❌ | 版本/能力不匹配，重启一万次也是同一结果 |
| `ProtocolViolation` | ❌ | 是确定性 bug，重启只会重复它 → 熔断 |

**三条硬规则**：

1. 每个 `invoke` **必须恰好产出一个终态**：`result` | `error` | 宿主合成的边界失败。
2. 宿主维护 **pending 表**；走到终点却没有终态帧 = `ProtocolViolation`，**不是成功**。
3. **空结果是业务决定；没有结果 = 边界失败。两者永不混同。**

规则 2 就是对上面缺口 ② 的**机制化免疫** —— 与其"记得检查返回值"，不如让"没有终态"成为一种被检出的状态。

### 7. 与既有 gateway 边车的关系：不合并，但共用回收

| | gateway 边车（现有） | 模块 Sidecar（本 ADR） |
|---|---|---|
| 传输 | HTTP + 端口 + SSE | **stdio + NDJSON** |
| 服务对象 | **一个**固定的、宿主自己写的 TS 程序 | **N 个**可插拔模块 |
| 隔离诉求 | 是"宿主的一个部件" | 是"第三方代码"：能力白名单、握手、降级 UI 只有它需要 |

**不合并的两条理由**：① HTTP/端口形态对 N 个模块意味着 **N 个端口** → 端口分配与 EADDRINUSE
变成新问题；stdio 无端口，该整类问题连同 ADR-0013 §2 的**端口快照**机制一并消失
（快照是为了"基址与 spawn 参数永远同值"，stdio 下没有第二个值可漂移）。
② 隔离诉求不同。

**共用的只有 `SidecarReaper`**（Job Object 是通用的）。

**反向适用**：本 ADR 的失败分类**也适用于现有 gateway** —— 缺口 ② 是存量债，
不因本 ADR 的落地而消失。**建议单独一批修**（改动集中在 `DispatchAsync` 的返回契约与 pending 记账）。

## 后果

**利好**
- 模块崩溃不再等于宿主崩溃（进程隔离），且**崩溃有名字**（`Kind`），能显示给用户。
- "没有结果"从"静默成功"变成一种**被检出**的状态 —— 消灭一类最难发现的 bug。
- stdio 形态让端口相关的一整类问题消失。
- 懒激活 + 折叠即挂起让"进程隔离"在**资源**上划算，而不只是架构上漂亮。

**代价与边界**
1. **失败面从 1 个进程变成 N 个**。每个模块都要有明确的"不可用"UI 表达 ——
   **今天 gateway 缺的正是这个**；不先补，进程化就是把**一个**静默失败变成 **N 个**。
2. **协议在定型前固化**的风险：P3 之后改一次失败分类若需动 >5 个文件，说明抽象漏了。
3. 每个模块多一份打包/构建目标（加第 3 个 Sidecar 时需手工改的配置文件应 ≤3 个，超出即说明打包没抽象好）。
4. **两侧各有一份 `initialize`/能力校验实现**（宿主 C#、SDK）。这是**有意接受**的重复，
   理由是它服务的是进程边界的两侧；但**判据（能力注册表）必须单源**，属 ADR-0020。
5. `.vscode`/打包脚本、`.github` 漂移检查都要覆盖新产物 —— CI 面变宽。

## 未决 / 延后

- **能力注册表的形状与安装期授权** → ADR-0019。
- **`contracts/` codegen 与 `--check` 漂移检查**（把 ADR-0013 §1 的范式从 TS 侧复制到 C# 侧）→ ADR-0020。
  **诚实标注：这会形成两个事实源**（TS 侧 / C# 侧），但它们服务两个不同的进程边界；
  强行统一要造跨语言 IDL 生成器，性价比不成立。
- **stdout 纪律的实测验证**（见 §2 的待确认项）。
- **gateway 边车的失败分类补课**（缺口 ②），作为独立批次。
- **SDK 的具体形状** → P3，与能力 API 同时定型。
- **WASM 沙箱** → 已由 ADR-0026/ADR-0027 落地（统一契约 `IModuleRuntime` + 运行时池 `ModuleRuntimePool`）。
