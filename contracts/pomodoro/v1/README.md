# pomodoro 模块契约 v1（ADR-0018 / ADR-0020）

模块 Sidecar 的**单一事实源**：宿主（C#）与模块（本仓库内 `src/PomodoroSidecar/`）两侧实现都
以此目录为判据。

## codegen（ADR-0020 §3，已落地 2026-09-30）

`protocol.json` + 四份 schema 是**源**；`tools/gen-module-contract.ps1` 生成
`gen/PomodoroContract.g.cs`（**两侧 csproj 以 Compile Link 编译同一份文件**——
常量层面零漂移）。再生成：`powershell -File tools/gen-module-contract.ps1`；
CI 以 `-Check` 校验漂移（手改 gen/*.g.cs 会被拒绝）。行为层面的漂移由
PomodoroSidecarTests 的线级字面量钉子承担。

## 所有权划分（本契约最重要的约定）

| 归属 | 内容 |
|---|---|
| **模块（sidecar 进程）** | 计时引擎全量：倒计时、阶段切换（Work→ShortBreak/LongBreak→Work）、完成计数与跨天清零、自动开始下一阶段、阶段结束检测 |
| **宿主** | 配置与状态的**持久化镜像**（回写 `PomodoroSettings`，CloudSync/AIToolService 等既有读者零改动）、阶段结束提醒（闪窗/弹窗）、每日活跃记录 +1、UI 渲染与动作下发 |

模块**不持久化任何状态**：宿主在 spawn 后用 `config.set` + `timer.arm` 重放现场
（含 `completedCount`/`completedDate`）。模块崩溃重启 = 同样的重放，无状态丢失窗口。

## 传输与帧（ADR-0018 §1/§3）

- stdio 上的 NDJSON，JSON-RPC 2.0；**stderr 专供诊断**。
- **模块先发第一帧** `initialize` 请求：`params = {protocolVersion, moduleId, capabilities, provides}`，
  宿主校验后回 result `{protocolVersion}`；不符 → 宿主 `HandshakeRejected` 并杀进程。
- 上行事件为**通知帧**（无 id）：`{"jsonrpc":"2.0","method":"event","params":{"topic":"state","payload":{…State}}}`。

## 方法（见 `pomodoro.methods.schema.json`）

`config.set` / `timer.arm` / `timer.start` / `timer.pause` / `timer.reset` / `mode.set` / `test.noise`
（最后一个只存在于仓库内模块：故意往 stdout 打一行非 JSON，是 ADR-0018 §2
「故意污染也不破坏协议」验收钉子的触发器；第三方分发版可剔除）。

## 事件（见 `pomodoro.events.schema.json`）

唯一 topic `state`：每秒一次（运行中）+ 每次状态跃迁立即一帧。`phaseEnded=true` 恰在
阶段结束的那一帧出现（携带 `endedMode`），随后若 `autoStartNext` 则紧跟新阶段的运行帧。

## 错误（见 `pomodoro.errors.schema.json`）

领域码 1000–1999 段（ADR-0018 §6 轴一右侧）。`data` 三约定：`kind` 机器可读、
`retryable` 布尔、`userMessage` 是 `@key` 而非中文。
