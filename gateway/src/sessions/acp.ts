/**
 * ACP 交互会话适配器（#363 批 3）：Agent Client Protocol 多轮会话。
 * 与 channels/acp.ts 一次性任务的差异：initialize/session_new 只做一次（start 阶段），
 * prompt 可多次送入；session/request_permission 不自动应答，改为上抛 permission_request
 * 事件等前端确认（批 3 权限确认交互）。
 * 分帧纪律：newline-delimited JSON-RPC 2.0（与 channels/acp.ts 同协议）。
 */
import { spawn } from "node:child_process";
import { buildNotification, buildRequest, buildResponse, parseLine } from "../jsonrpc.ts";
import type { PermissionOption, SessionAdapter, SessionEvent, SessionSpec } from "./types.ts";

/** ACP session/update 通知 → 会话事件（纯函数，可测）。映射：agent_message_chunk→text_delta；agent_thought_chunk→thinking；tool_call→tool_call。 */
export function parseAcpSessionUpdate(params: unknown): SessionEvent | null {
  const update = (params as { update?: Record<string, unknown> } | undefined)?.update;
  if (update === undefined) return null;
  const kind = update["sessionUpdate"] ?? update["kind"];
  if (kind === "agent_message_chunk") {
    const content = update["content"] as { text?: string } | undefined;
    const text = content?.text;
    return typeof text === "string" && text.length > 0 ? { kind: "text_delta", arg: text } : null;
  }
  if (kind === "agent_thought_chunk") {
    const content = update["content"] as { text?: string } | undefined;
    const text = content?.text;
    return typeof text === "string" && text.length > 0 ? { kind: "thinking", arg: text } : null;
  }
  if (kind === "tool_call") {
    const title = update["title"] as string | undefined;
    const rawInput = update["rawInput"] as { cmd?: string } | undefined;
    const name = title ?? rawInput?.cmd ?? "tool";
    return { kind: "tool_call", arg: name };
  }
  return null;
}

/** ACP session/request_permission 参数 → permission_request 事件载荷（纯函数）。 */
export function buildPermissionRequestEvent(requestId: string, params: unknown): SessionEvent {
  const p = params as { toolCall?: { title?: string; toolCallId?: string }; options?: PermissionOption[] } | undefined;
  const toolName = p?.toolCall?.title ?? p?.toolCall?.toolCallId ?? "tool";
  return {
    kind: "permission_request",
    arg: toolName,
    requestId,
    options: p?.options ?? [],
  };
}

export function createAcpSession(spec: SessionSpec, cwd?: string): SessionAdapter {
  let onEvent: (ev: SessionEvent) => void = () => {};
  let child: ReturnType<typeof spawn> | null = null;
  let buffer = "";
  let disposed = false;
  let turnOpen = false;
  let nextId = 1;
  let sessionId: string | undefined;
  const pending = new Map<number, (result: unknown, error?: unknown) => void>();
  /** 待应答的权限请求：requestId（事件侧）→ JSON-RPC 请求 id（进程侧）。 */
  const permissionMap = new Map<string, number>();

  const emit = (ev: SessionEvent) => {
    if (!disposed) onEvent(ev);
  };

  /** 每回合恰好一个终态（ADR-0018）：闩落一次即关。 */
  const finishTurn = (ev: SessionEvent) => {
    if (!turnOpen) return;
    turnOpen = false;
    emit(ev);
  };

  const send = (line: string) => {
    try { child?.stdin?.write(line + "\n"); } catch { /* 会话已死 */ }
  };

  const request = (method: string, params?: unknown): Promise<unknown> =>
    new Promise((res) => {
      const id = nextId++;
      pending.set(id, (result, error) => res(error ?? result));
      send(buildRequest(id, method, params));
    });

  const handleLine = (line: string) => {
    const msg = parseLine(line);
    if (msg === null) return;
    if (msg.kind === "response" && msg.id !== undefined) {
      pending.get(msg.id)?.(msg.result, msg.error);
      pending.delete(msg.id);
      return;
    }
    if (msg.kind === "request" && msg.id !== undefined) {
      if (msg.method === "session/request_permission") {
        // 不自动应答：上抛事件等前端确认（批 3 与一次性通道的分水岭）
        const rid = `perm-${msg.id}`;
        permissionMap.set(rid, msg.id);
        emit(buildPermissionRequestEvent(rid, msg.params));
      } else {
        // 未知请求回 -32601（与 channels/acp.ts 同策略）
        send(buildResponse(msg.id, undefined, { code: -32601, message: `method not found: ${msg.method}` }));
      }
      return;
    }
    if (msg.kind === "notification" && msg.method === "session/update") {
      const ev = parseAcpSessionUpdate(msg.params);
      if (ev !== null) emit(ev);
    }
  };

  return {
    start(cb) {
      onEvent = cb;
      const argList = spec.args.trim().length === 0 ? [] : spec.args.split(" ").filter((a) => a.length > 0);
      // ACP 适配器多为 .cmd 垫片（dsh.cmd）；command 由 registry 声明，此处直接 spawn
      child = spawn("cmd.exe", ["/c", spec.command, ...argList], {
        stdio: ["pipe", "pipe", "pipe"],
        windowsHide: true,
        cwd,
        env: { ...process.env },
      });
      child.stdout!.setEncoding("utf8");
      child.stdout!.on("data", (chunk: string) => {
        buffer += chunk;
        let idx: number;
        while ((idx = buffer.indexOf("\n")) >= 0) {
          const line = buffer.slice(0, idx);
          buffer = buffer.slice(idx + 1);
          handleLine(line);
        }
      });
      child.stderr!.setEncoding("utf8");
      child.stderr!.on("data", () => { /* 适配器日志噪声忽略 */ });
      child.on("error", (err) => {
        finishTurn({ kind: "failed", arg: err.message });
      });
      child.on("close", (code) => {
        if (!disposed) finishTurn({ kind: "failed", arg: `ACP 进程退出（code ${code ?? "?"}）` });
      });
      // 启动握手：initialize → initialized → session/new → session_init
      void (async () => {
        try {
          const initResult = await request("initialize", {
            protocolVersion: 1,
            clientCapabilities: {},
            clientInfo: { name: "sidedesk-gateway", version: "0.1.0" },
          });
          const initErr = asRpcError(initResult);
          if (initErr !== null) throw new Error(`initialize error ${initErr}`);
          send(buildNotification("initialized"));
          const newSession = await request("session/new", { cwd: cwd ?? process.cwd(), mcpServers: [] });
          const newSessionErr = asRpcError(newSession);
          if (newSessionErr !== null) throw new Error(`session/new error ${newSessionErr}`);
          sessionId = (newSession as { sessionId?: string } | undefined)?.sessionId;
          emit({ kind: "session_init", arg: sessionId });
        } catch (err) {
          finishTurn({ kind: "failed", arg: String(err) });
        }
      })();
    },
    prompt(text) {
      turnOpen = true;
      const promptPayload = spec.promptBlocks === true ? [{ type: "text", text }] : text;
      void request("session/prompt", { sessionId, prompt: promptPayload }).then((result) => {
        const err = asRpcError(result);
        if (err !== null) {
          finishTurn({ kind: "failed", arg: `prompt error ${err}` });
          return;
        }
        const stop = result as { stopReason?: string } | undefined;
        finishTurn({ kind: "done", arg: stop?.stopReason });
      });
    },
    respondPermission(requestId, optionId) {
      const rpcId = permissionMap.get(requestId);
      if (rpcId === undefined) return;
      permissionMap.delete(requestId);
      const result = optionId === null ? { outcome: "cancelled" } : { outcome: "selected", optionId };
      send(buildResponse(rpcId, result));
    },
    dispose() {
      if (disposed) return;
      onEvent({ kind: "cancelled" }); // 先上抛终态再落闩
      disposed = true;
      turnOpen = false;
      const c = child;
      child = null;
      try { c?.stdin?.end(); } catch { /* 已关 */ }
      killTree(c?.pid);
    },
  };
}

/** JSON-RPC 错误响应 → 可读串；非错误返回 null（与 channels/acp.ts 的 asError 同判据）。 */
function asRpcError(r: unknown): string | null {
  const e = r as { code?: unknown; message?: unknown } | null;
  return e !== null && typeof e === "object" && typeof e.code === "number" && typeof e.message === "string"
    ? `${e.code}: ${e.message}`
    : null;
}

function killTree(pid: number | undefined): void {
  if (pid === undefined) return;
  try {
    // taskkill /t 终止进程树（与 channels/cli.ts 的 killTree 同策略）
    spawn("taskkill", ["/pid", String(pid), "/f", "/t"], { windowsHide: true, stdio: "ignore" });
  } catch { /* 进程已退出 */ }
}
