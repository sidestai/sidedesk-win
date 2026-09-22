# ADR-0013：TS↔C# 边界——契约单一事实源与边车生命周期收口

- 日期：2026-09-22
- 状态：已接受（批 2 落地）
- 关联：issue #90、#65（边车引入）、#78（tuning 数据层）、ADR-0011/0012（整改路线）

## 背景

体检（2026-09-22）发现宿主与 gateway 边车靠 HTTP+SSE+字符串字段名缠在一起，**无 IDL/schema/codegen**，
`AgentEvent.kind` 有 4 处定义、"两边都要改"的散弹点 15 个；更严重的是四个真 bug：

1. **边车进程无人回收**：`_sidecar` 只赋值不释放，无 Kill/Job Object，`App.OnExit` 不碰它——
   宿主退出后 node 继续存活（Windows 子进程不随父进程退出）
2. **健康超时泄漏**：超时分支既不杀进程也不置失败位，下次 `Process.Start` 覆盖句柄 → 反复失败可堆出多个 node
3. **提供商表冲突**：C# `AIConfig` 25 家 vs TS `CHAT_PROVIDERS` 9 家；语音面板选「文心一言」→
   分类静默回落 deepseek、回答报 `unknown chat provider`（选得到但必失败）
4. **端口双源**：C# 逐次读 Tuning 而 `HttpClient` 基址在静态构造时固化，会话中改配置即错配；
   TS 侧还有第二份默认值 19701

另有死代码 `ClaudeCliService.cs`（158 行，链路 #65 已迁边车，零生产调用点）。

## 决策

### 1. 契约单一事实源：TS 侧定义，C# 侧生成，CI 校验漂移

- `gateway/src/channels/cli.ts` 导出**运行时**常量 `AGENT_EVENT_KINDS` / `SSE_DATA_PREFIX`
  （类型 union 引用常量，改一处即编译期联动）；`server.ts` 的 sseJob 消费同一常量
- `gateway/tools/gen-contract.ts`：从上述常量 + `chat/providers.ts` 生成
  `src/SideDesk/Services/AgentGateway/GatewayContract.cs`（auto-generated 头，手改无效）；
  `--check` 模式供 CI 做漂移检查（产物与源不一致即红）
- 宿主的事件白名单、SSE 前缀全部改用 `GatewayContract`——本文件里不再出现这些字符串字面量

**不做的**：`/dispatch` 字段名与 chat 凭据形状暂不 codegen（server.ts 内联字面量，抽取侵入大），
列为遗留；provider→环境变量映射（`BuildProviderEnv`）**有意留在宿主**——它是宿主的知识
（spawn 时注入子进程环境，边车无从知晓），不是双份实现。

### 2. 生命周期：双保险回收 + 端口快照 + 端口必填

- `SidecarReaper`（internal，产品侧精简版 ProcessReaper/#54）：边车挂 kill-on-close Job Object——
  宿主崩溃/被杀时内核回收边车及其子进程（agent 拉起的 CLI）；挂载失败不阻断（可用性优先，与测试侧取向不同）
- `App.OnExit` 显式调 `AgentGatewayClient.Shutdown()`：正常退出的确定路径
- 健康超时 → 杀进程清场，但**不置永久失败闩**（超时可能是冷启动慢，允许重试）
- 端口改**快照**（首次读取定终身）：HttpClient 基址与 spawn 参数永远同值；TS 侧 `--port` 必填、
  漏传 fail-fast——消灭第二份默认值

### 3. 提供商表：TS 为准并补齐到 20 家

`CHAT_PROVIDERS` 补齐 AIConfig 全部内置厂商（baseUrl/默认模型对齐；anthropic 用其 OpenAI 兼容端点）。
原则：**宿主可选列表 ⊆ 边车可路由集合**——语音面板选得到的，chat 路径必须接得住。
已知遗留：AIConfig 里 openai/qwen 的 baseUrl 缺 `/v1`（宿主自带 AI 聊天路径的存量问题，不在本批动）。

### 4. 任务前缀单源：两侧同读 tuning.json

新增 `Framework.Tuning.Strings(section, key, fallback)`（数组读取器）；C# 的 `TaskPrefixes`
从 `router.taskPrefixes` 读（原为硬编码，改 json 只对 TS 生效的漂移点就此消灭）。
**这是本 ADR 覆盖 Framework/ 改动的原因**：数据层读取器是单源策略的落点。

### 5. 删除死代码 `ClaudeCliService`

链路已在边车（`channels/cli.ts` 的 parseClaudeStreamLine），宿主侧 158 行零调用的旧实现删除
（连同其单测与 registry 条目）——留着只会让人改错地方。

### 明确不合并的两张清单

`EnvScanService.ToolTable`（体检清单：含 GUI 探测、aider/opencode 等非路由工具）与
`gateway/src/registry.ts`（路由清单：含别名/通道优先级）**服务不同目的，保持两份**，
各自文件头已注明分工；强行合并会把两种演进节奏绑死。

## 后果

- 散弹点 15 → 剩 10（契约相关的前 5 项归零：前缀/提供商/kind/SSE 前缀/provider-env 定性为宿主职责）
- 边车退出即回收（实测路径：启动 → 下发任务拉起 node → 退出应用 → 无 node 残留）
- CI 新增一道契约漂移检查；TS 改 kind/提供商而忘再生成 → PR 直接红
- 遗留：`/dispatch` 字段名与 chat 凭据形状仍靠字符串对位（低危：两侧同仓同 PR 改动率高）
