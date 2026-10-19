# ADR-0031：统一命令总线（跨语言横向调用 + sd CLI）

- 日期：2026-10-07
- 状态：**已落地（P1 #384：总线核心 + native 端；P2 #389：HTML 桥 + sidecar 接入；P3 #399：HTTP 端点 + sd.exe CLI）**
- 关联：issue #384、#389、#399；ADR-0018（模块 Sidecar 运行时）、ADR-0019（能力白名单——本 ADR 落地其 §3 的 `provides` 半部）、ADR-0025（组合根）、ADR-0027（模块运行时契约与池）

## 背景

三套扩展体系各自为政，全部是「X→宿主」星型，插件/模块之间无法横向调用：

| 体系 | 注册面 | 缺口 |
|---|---|---|
| native 插件 | `ISideDeskPlugin` 仅生命周期 | 无宿主动作通道，更无互调 |
| HTML 插件 | 桥方法集硬编码 5 个（getConfig/setConfig/openUrl/aiChat/aiInfo） | 方法集封闭、单向 |
| sidecar 模块 | `ModuleApiBus` 宿主单方注册（ADR-0019 §3 禁模块注册） | 模块只能消费、不能提供 |

跨语言（C#/JS/TS）调用只能写宿主胶水代码——每加一个互调点就要改宿主，这与「插件体系横向生长」的目标相悖。

## 决策

### 1. 统一命令总线 CommandBus（新建，与 ModuleApiBus 共存零迁移）

`ModuleApiBus` 的线程安全前提是「handler 表启动期注册后只读」，且其路由判据（能力授权）与命令路由语义不同源——**不扩展它**。新总线 `Services/Commands/CommandBus.cs` 经组合根登记（ADR-0025），语义是「任意提供方注册、任意调用方横向调用」。

与 ADR-0019 §3 的边界调和：本 ADR **落地 §3 的 `provides` 半部而非推翻**——注册 ≠ 能力消费；注册方仍受信任分层约束（native 进程内全权限 / HTML 按 manifest permissions / sidecar 按 manifest `provides`）。§4 的「方法名以提供方 id 起头」沿用为命令全名规则。

### 2. 通信分层（用户 2026-10-07 定调，本 ADR 沿用为仓库原则）

| 层 | 适用 | 机制 | 分期 |
|---|---|---|---|
| 进程内 API | 同语言可信插件（native C#） | `ICommandProvider` + `ICommandRegistry`（锁死前缀） | P1 ✅ |
| IPC/HTTP + sidecar | 跨语言或需隔离（HTML/JS、TS sidecar） | 桥方法往返 / `IModuleRuntime.InvokeAsync` 下发 | P2 |
| CLI | 编译/扫描/导出类工具型任务 | `sd.exe`（src/sd，零项目引用）→ 宿主 `CommandBusHttpService`（HttpListener 仅绑 127.0.0.1，与 HttpServerService 同款零依赖；端口 `RuntimeConfig` 键 `bus.port`，默认 19193） | P3 ✅ |

### 3. 命令模型与防护

- 全名 `provider.command`（各段 `^[a-z][a-z0-9-]{0,63}$`，kebab，沿用 ADR-0019 §4）；保留前缀 `host.` 仅宿主自身可注册
- `Declare` 幂等整集替换；坏声明不抛（只记审计）——一个插件的坏声明不阻断其余插件
- 防护：hop 深度 >4 拒（互调环，AsyncLocal 记账）+ per-provider 在飞 ≤16 + 超时 10s（CancellationToken + WhenAny 双保险）+ 全量审计（RuntimeLog 分类 `Commands`）
- **终态硬规则**（与 ModuleSidecarHost pending 表同源）：provider 注销时在飞调用以 `provider_gone`（4104）终态完成——「走到终点必有终态」
- 错误码段：3001 name_invalid / 3002 not_authorized（P2 鉴权接入点）/ 4101 timeout / 4102 hop_limit / 4103 busy / 4104 provider_gone / -32601 command_not_found / -32603 handler_error

### 4. CLI 的 i18n 豁免

`sd.exe` 是开发者调试面（零项目引用、独立 console 工程），输出为英文短句 + 错误码，不经 `Lang.T`——**豁免红线 #1**（该红线约束的是终端用户可见 UI 文案）。CLI 不做随包分发，不进 UI 层。

### 5. 终态演进：前后端拆分（方向性记录，非本期范围）

sd.exe 的长期定位可演化为**后端宿主**（无头进程承载命令总线 + 无 UI 服务），sidedesk.exe 退为纯前端消费者。前提是 Services 层 UI 解耦（`WireUiCallbacks` 一系）推进到位。本 ADR 的契约设计已为此预留：HTTP 端点面向**契约**而非面向进程——届时换监听者，契约不变。后端化单独立项，不塞进 #384。

### 6. 模块外部调用桥（#742）：外部词法 module:: 唯一映射处

§1–§5 覆盖「**提供方**怎么把命令挂上总线」。模块**被**调用时此前只有卡片动作一条路（`ModuleUiRuntime` 直接下发模块方法）。#742 补上外部调用面：把**外部词法** `module::<moduleId>::<method>` 归一化为模块方法调用。

- **为什么不自接总线词法**：外部调用方（按钮、脚本、将来的自定义 scheme）不该认识总线的点号分段，总线也不该认识 `::` 分隔——两种词法各有一侧不认识，映射**只留一处**（`Services/Modules/ModuleInvocationRouter.cs`）。第二份实现必然漂移（ADR-0019 §5 同款态度）。
- **复用既有链路**：归一化后仍走 `ModuleUiRuntime`（拉起边车 → 拿终态回复），本桥只在它之前补一次**只读三态检查**。命令总线那条 `command.invoke`（要求模块先 `commands.declare`）是模块作者的额外声明；本桥面向「调用模块自己的方法」，与卡片动作同路，判据不分叉。
- **四态终态**：`not_installed` / `artifact_missing` / `spawn_failed` / `module_error` 互不冒充，调用点据此决定引导到哪（未装 → 插件页模块区、产物缺失 → 提示重装、业务错误 → 原样展示模块的话）。「未授权」**不是**四态之一——ADR-0019 授权的是「模块能用哪些宿主能力族」，不是「模块能不能被调」；未授权在模块真去要能力时由 `ModuleApiBus` 回 2002。
- **宿主命令**：`ModuleInvocationHostCommand` 注册 `host.module-invoke`（provider 固定 host），参数 `{ invocation, value? }`，四态与结果原样透出——`sd.exe invoke` 与 127.0.0.1:19193 这两个现成外部面立刻就能调 `module::vcode::open`。
- **会话一次性语义**：外部调用不复用卡片级的 ByCard 共享运行器，按调用建临时 `ModuleUiRuntime` 并在完成后 `Dispose` 归还池（ADR-0027 配额不泄漏）。

## 后果

- 新增 4 个 Services 公有类（CommandBus / CommandDescriptor / ICommandProvider / ICommandRegistry）+ logCategories `Commands`，均已登记 registry.json
- `PluginLoaderService` 构造签名变化（internal，注入 CommandBus）——测试宿主不装配容器时降级跳过注册
- native 插件实现 `ICommandProvider` 即被接线（可选接口，`ISideDeskPlugin` 契约零破坏）
- WASM 不可信层一期恒拒注册（ABI v1 无上行请求通道——缺口记录在案，非疏漏）
