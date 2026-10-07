/**
 * 交互会话契约（#363，ADR-0013 单源延伸）：与 /dispatch 一次性任务模型并存。
 * 事件 kind 名单由此经 gateway/tools/gen-contract.ts 生成进宿主 GatewayContract.cs——
 * 新增 kind 只改这里，CI 漂移检查强制两侧同步。
 *
 * 与 AgentEvent（channels/cli.ts）的差异：会话事件承载**完整文本**（前端逐字渲染），
 * 不做 80 字符截断；session_init 携带引擎侧会话 id（恢复语义的锚点，批 3 启用）。
 */
export const SESSION_EVENT_KINDS = [
  "session_init",
  "text_delta",
  "thinking",
  "tool_call",
  "done",
  "failed",
  "cancelled",
] as const;

/** 会话统一事件。arg 语义随 kind：text_delta/thinking=完整文本块；tool_call=工具名；done=最终文本；failed=原因；session_init=引擎侧会话 id。 */
export interface SessionEvent {
  kind: (typeof SESSION_EVENT_KINDS)[number];
  arg?: string;
  seconds?: number;
  turns?: number;
}

/** 会话通道声明（registry.ts AgentDef.session）：kind 决定适配器工厂，command/args 为启动形态。 */
export interface SessionSpec {
  kind: "claude-stream-json" | "pi-rpc" | "opencode-http";
  command: string;
  args: string;
}

/**
 * 会话适配器：每种引擎一个实现（#363 批 1 claude-stream-json；批 2 pi-rpc / opencode-http）。
 * 纪律（与 ADR-0018 硬规则同族）：
 * - 每次 prompt 恰好一个终态事件（done/failed/cancelled）——管理器据此复位 busy；
 * - 启动失败（ENOENT 等）也必须落成 failed 事件，绝不让会话无声挂死；
 * - dispose 幂等。
 */
export interface SessionAdapter {
  /** 启动引擎进程并接线事件流；onEvent 由管理器注入（落日志 + 广播 SSE）。 */
  start(onEvent: (ev: SessionEvent) => void): void;
  /** 送入一轮用户输入；事件经 onEvent 回流，回合结束以 done/failed/cancelled 为界。 */
  prompt(text: string): void;
  /** 终止引擎进程并释放资源（幂等）。 */
  dispose(): void;
}
