# dsh 模块契约 v1（ADR-0018 / ADR-0020）

模块 Sidecar 的**单一事实源**：宿主（C#）与模块（本仓库内 `src/DshSidecar/`）两侧实现都
以此目录为判据。本模块把 DeepSeek DSH 桌面版（deepseek-ai/deepseek-harness）作为外部
应用纳管：探测安装/运行态、经深链启动/聚焦、状态卡片（issue 176）。

## codegen（ADR-0020 §3）

`protocol.json` + 四份 schema 是**源**；`tools/gen-module-contract.ps1 -Module dsh` 生成
`gen/DshContract.g.cs`（**两侧 csproj 以 Compile Link 编译同一份文件**——常量层面零漂移）。
再生成：`powershell -File tools/gen-module-contract.ps1 -Module dsh`；CI 以 `-Check -Module dsh`
校验漂移（手改 gen/*.g.cs 会被拒绝）。行为层面的漂移由 DshSidecarTests 的线级字面量钉子承担。

## 所有权划分（本契约最重要的约定）

| 归属 | 内容 |
|---|---|
| **模块（sidecar 进程）** | DSH 探测（安装目录/PATH 双路，判据与网关 registry 的 resolveDirs 互为镜像）、运行态检测（按进程名）、激活（深链 `dsh://open`，UseShellExecute） |
| **宿主** | 卡片生命周期（懒激活/重试/降级态）、状态渲染（DshSource 词表）、扫描/打开动作下发；AI 助手按钮接管（#494：`DshAiChatLauncher` 按 `AIChatMode=dsh` 分流，同样经 `dsh.open` 呼出/聚焦——模块明确答 `not_installed` 才提示，边车失败状态未知不误报；DSH 自升级不影响探测/深链，本链路免随版重实现） |

模块**不持久化任何状态**：DSH 的真实状态在文件系统与进程表里，每次 scan 现查。
DSH 自身（GUI/CLI/会话）完全不被本模块管理——那是 DSH 应用与网关 dsh 通道（issue 175）的领域。

## 传输与帧（ADR-0018 §1/§3）

与 pomodoro 同款：stdio NDJSON / JSON-RPC 2.0，模块先发 `initialize`；上行事件为通知帧
`{"jsonrpc":"2.0","method":"event","params":{"topic":"state","payload":{…}}}`。

## 方法（见 `dsh.methods.schema.json`）

- `dsh.scan`：探测安装与运行态（只读）。握手后宿主第一时间调用；result = 完整 dshState。
- `dsh.open`：启动/聚焦（深链 `dsh://open`，GUI 单实例幂等）。失败回领域错误 1003。

## 事件（见 `dsh.events.schema.json`）

唯一 topic `state`：每次状态跃迁一帧（scan/open 落点后必发）。本模块无周期帧。

## 错误（见 `dsh.errors.schema.json`）

领域码 1003 `activation_failed`（retryable）。scan 失败不设错误码——回落
`not_installed` + `detail`（探测不到 = 对用户而言就是未安装）。

## 测试注入

CI 无 DSH：`DSH_SIDECAR_INJECT` 环境变量（JSON `{"state":"running",…}`）让模块跳过真实
探测直接返回注入态，`dsh.open` 在注入态只回 State 不真启动。仅测试宿主使用。
