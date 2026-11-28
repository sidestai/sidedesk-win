/**
 * pi 交互会话适配器（#363 批 2）：`pi --mode rpc --no-session` 的 JSONL 双向协议。
 * 分帧纪律（docs/rpc.md）：严格按 LF 切分（禁 readline——U+2028/2029 会被误判为行界）。
 * 回合边界：prompt 响应 disposition="handled" 或 success:false 立即终态；
 * 否则以 agent_settled 为真终态（agent_end 只是低层 run 结束，重试/压缩/跟进还可能继续）。
 */
import { spawn } from "node:child_process";
import { killTree } from "../channels/cli.ts";
import type { SessionAdapter, SessionEvent, SessionSpec } from "./types.ts";

/**
 * pi stdout 会话事件行 → 会话事件（纯函数，可测）。
 * 映射：message_update 的 text_delta/thinking_delta → text_delta/thinking（增量直接上抛）；
 * tool_execution_start → tool_call（实际执行才显形，toolcall_start 是提案不算）；
 * agent_settled → done（真终态）。其余事件（turn 系 / message 系 / agent_start / agent_end 等）返回 null。
 */
export function parsePiEvent(line: string): SessionEvent | null {
  const t = (line ?? "").trim();
  if (t.length === 0) return null;
  let root: Record<string, unknown>;
  try {
    const parsed: unknown = JSON.parse(t);
    if (typeof parsed !== "object" || parsed === null) return null;
    root = parsed as Record<string, unknown>;
  } catch {
    return null;
  }
  const type = root["type"];
  if (type === "message_update") {
    const ev = root["assistantMessageEvent"] as Record<string, unknown> | undefined;
    const evType = ev?.["type"];
    if (evType === "text_delta") {
      const delta = ev?.["delta"];
      return typeof delta === "string" && delta.length > 0 ? { kind: "text_delta", arg: delta } : null;
    }
    if (evType === "thinking_delta") {
      const delta = ev?.["delta"];
      return typeof delta === "string" && delta.length > 0 ? { kind: "thinking", arg: delta } : null;
    }
    return null;
  }
  if (type === "tool_execution_start") {
    const name = root["toolName"];
    return typeof name === "string" && name.length > 0 ? { kind: "tool_call", arg: name } : null;
  }
  if (type === "agent_settled") return { kind: "done" };
  return null;
}

/** 用户输入 → stdin prompt 命令帧（纯函数，可测）。id 用于回包关联。 */
export function buildPiPromptCommand(id: string, text: string): string {
  return JSON.stringify({ id, type: "prompt", message: text });
}

/** get_state 命令帧（纯函数）：取 sessionId 作 session_init 的 arg。 */
export function buildPiGetStateCommand(id: string): string {
  return JSON.stringify({ id, type: "get_state" });
}

/**
 * get_state 响应行 → session id（纯函数）；非 get_state 成功响应返回 null。
 * 响应形态：{id, type:"response", command:"get_state", success:true, data:{sessionId,...}}。
 */
export function parsePiGetStateSessionId(line: string): string | null {
  const t = (line ?? "").trim();
  if (t.length === 0) return null;
  try {
    const root = JSON.parse(t) as Record<string, unknown>;
    if (root["type"] !== "response" || root["command"] !== "get_state") return null;
    if (root["success"] !== true) return null;
    const data = root["data"] as Record<string, unknown> | undefined;
    const sid = data?.["sessionId"];
    return typeof sid === "string" && sid.length > 0 ? sid : null;
  } catch {
    return null;
  }
}

/** prompt 命令响应行 → 立即终态（handled/success:false）或 null（转入事件流等待 agent_settled）。 */
export function parsePiPromptResponse(line: string): SessionEvent | null {
  const t = (line ?? "").trim();
  if (t.length === 0) return null;
  try {
    const root = JSON.parse(t) as Record<string, unknown>;
    if (root["type"] !== "response" || root["command"] !== "prompt") return null;
    if (root["success"] !== true) {
      const err = root["error"];
      return { kind: "failed", arg: typeof err === "string" ? err : "prompt 被拒绝" };
    }
    const data = root["data"] as Record<string, unknown> | undefined;
    // handled = 扩展消费了 prompt，不会有 run 启动，立即终态（docs/rpc-commands.md#prompt）
    if (data?.["disposition"] === "handled") return { kind: "done" };
    return null;
  } catch {
    return null;
  }
}

export function createPiSession(spec: SessionSpec, cwd?: string): SessionAdapter {
  let onEvent: (ev: SessionEvent) => void = () => {};
  let child: ReturnType<typeof spawn> | null = null;
  let buffer = "";
  let disposed = false;
  let turnOpen = false;
  let cmdSeq = 0;

  const emit = (ev: SessionEvent) => {
    if (!disposed) onEvent(ev);
  };

  /** 每回合恰好一个终态（ADR-0018 同族纪律）：闩落一次即关。 */
  const finishTurn = (ev: SessionEvent) => {
    if (!turnOpen) return;
    turnOpen = false;
    emit(ev);
  };

  const handleLine = (line: string) => {
    // 先试 get_state 响应（session_init 锚点），再试 prompt 响应终态，最后试事件流
    const sid = parsePiGetStateSessionId(line);
    if (sid !== null) {
      emit({ kind: "session_init", arg: sid });
      return;
    }
    const promptEv = parsePiPromptResponse(line);
    if (promptEv !== null) {
      finishTurn(promptEv);
      return;
    }
    const ev = parsePiEvent(line);
    if (ev !== null) {
      if (ev.kind === "done") finishTurn(ev);
      else emit(ev);
    }
  };

  return {
    start(cb) {
      onEvent = cb;
      // pi 在 Windows 是 npm .cmd 垫片，必须过 cmd /c（与 claude 同形态）
      child = spawn("cmd.exe", ["/c", spec.command, ...splitArgs(spec.args)], {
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
      child.stderr!.on("data", () => { /* 诊断走 stderr，不入协议流（docs/rpc.md） */ });
      child.on("error", (err) => {
        finishTurn({ kind: "failed", arg: err.message });
      });
      child.on("close", (code) => {
        if (!disposed) finishTurn({ kind: "failed", arg: `pi 进程退出（code ${code ?? "?"}）` });
      });
      // 启动后立刻取 sessionId（session_init 锚点，批 3 --resume 恢复用）
      try {
        child.stdin!.write(buildPiGetStateCommand(`gs-${++cmdSeq}`) + "\n");
      } catch { /* stdin 未就绪则由 close 显形 */ }
    },
    prompt(text) {
      turnOpen = true;
      try {
        child?.stdin?.write(buildPiPromptCommand(`p-${++cmdSeq}`, text) + "\n");
      } catch (err) {
        finishTurn({ kind: "failed", arg: `stdin 写入失败：${String(err)}` });
      }
    },
    respondPermission() { /* pi 权限走 --mode rpc 扩展自动应答，无会话内权限请求 */ },
    dispose() {
      if (disposed) return;
      onEvent({ kind: "cancelled" }); // 先上抛终态再落闩（emit 会拦 disposed 后的事件）
      disposed = true;
      turnOpen = false;
      const c = child;
      child = null;
      try { c?.stdin?.end(); } catch { /* 已关 */ }
      killTree(c?.pid);
    },
  };
}

function splitArgs(args: string): string[] {
  return args.trim().length === 0 ? [] : args.split(" ").filter((a) => a.length > 0);
}
