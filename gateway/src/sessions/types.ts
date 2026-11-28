/**
 * 交互会话契约（#363，ADR-0013 单源延伸）：与 /dispatch 一次性任务模型并存。
 * 事件 kind 名单由此经 gateway/tools/gen-contract.ts 生成进宿主 GatewayContract.cs——
 * 新增 kind 只改这里，CI 漂移检查强制两侧同步。
 *
 * 与 AgentEvent（channels/cli.ts）的差异：会话事件承载**完整文本**（前端逐字渲染），
 * 不做 80 字符截断；session_init 携带引擎侧会话 id（恢复语义的锚点）；
 * permission_request 携带选项清单（批 3 权限确认交互）。
 */
export const SESSION_EVENT_KINDS = [
  "session_init",
  "text_delta",
  "thinking",
  "tool_call",
  "permission_request",
  "done",
  "failed",
  "cancelled",
] as const;

/** 权限选项（ACP session/request_permission 的 options[] 元素，原样透传）。 */
export interface PermissionOption {
  optionId?: string;
  kind?: string;
  name?: string;
}

/**
 * 会话统一事件。arg 语义随 kind：text_delta/thinking=完整文本块；tool_call=工具名；
 * done=最终文本；failed=原因；session_init=引擎侧会话 id；permission_request=权限请求工具名。
 * 权限请求的选项清单走 options 字段，关联 id 走 requestId（应答时原样回传）。
 */
export interface SessionEvent {
  kind: (typeof SESSION_EVENT_KINDS)[number];
  arg?: string;
  seconds?: number;
  turns?: number;
  /** permission_request 时的选项清单（其余 kind 为 undefined）。 */
  options?: PermissionOption[];
  /** permission_request 的关联 id（POST /sessions/:id/permission 时原样回传）。 */
  requestId?: string;
}

/** 会话通道声明（registry.ts AgentDef.session）：kind 决定适配器工厂，command/args 为启动形态。 */
export interface SessionSpec {
  kind: "claude-stream-json" | "pi-rpc" | "opencode-http" | "acp";
  command: string;
  args: string;
  /** ACP 会话的 prompt 形态（#175）：true = ContentBlock[]（DSH 严格校验要求）。 */
  promptBlocks?: boolean;
  /**
   * 恢复参数模板（#592）：`{id}` 占位符换成引擎侧会话 id（session_init 事件里的那个）。
   * **只在这里声明**——适配器不得再写一份引擎差异。未声明 = 该引擎不支持恢复，
   * 带 resume 建会话返回 `resume_unsupported`（宁可不做，也不要假装恢复）。
   */
  resumeArgs?: string;
}

/**
 * 会话适配器：每种引擎一个实现（#363 批 1 claude-stream-json；批 2 pi-rpc / opencode-http；批 3 acp）。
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
  /** 应答权限请求（permission_request 事件的 requestId 对应的选项）；选中项 optionId，null = 用户取消。 */
  respondPermission(requestId: string, optionId: string | null): void;
  /** 终止引擎进程并释放资源（幂等）。 */
  dispose(): void;
}
