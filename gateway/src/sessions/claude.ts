/**
 * claude 交互会话适配器（#363）：`claude -p --input-format stream-json --output-format stream-json`
 * 双向流式 JSON——stdin 逐行写 user 消息（多轮），stdout 逐行吐事件。
 * 回合边界：result 事件 = 本轮终态（done/failed）；会话级 session_id 自 system/init 提取
 * （--resume 恢复留批 3，锚点已落）。
 */
import { spawn } from "node:child_process";
import { claudePermissionArgs, killTree } from "../channels/cli.ts";
import { tuningString } from "../config/resources.ts";
import type { SessionAdapter, SessionEvent, SessionSpec } from "./types.ts";

/** claude stream-json 行 → 会话事件（纯函数，可测）。与一次性通道的差异：文本不截断（前端逐字渲染）。 */
export function parseClaudeSessionLine(line: string): SessionEvent | null {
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
  if (type === "system") {
    if (root["subtype"] !== "init") return null;
    const sid = root["session_id"];
    return { kind: "session_init", arg: typeof sid === "string" ? sid : undefined };
  }
  if (type === "assistant") {
    const message = root["message"] as Record<string, unknown> | undefined;
    const content = message?.["content"];
    if (!Array.isArray(content)) return null;
    // 一条 assistant 消息可能同时含文本与工具块：工具优先显形（与一次性通道同判据），
    // 文本块逐块上抛（多块不合并——前端按到达序渲染即可）
    const tools: string[] = [];
    let firstText: string | undefined;
    for (const part of content) {
      if (typeof part !== "object" || part === null) continue;
      const p = part as Record<string, unknown>;
      if (p["type"] === "tool_use") tools.push(String(p["name"] ?? "tool"));
      else if (p["type"] === "text" && firstText === undefined && typeof p["text"] === "string")
        firstText = p["text"];
    }
    if (tools.length > 0) return { kind: "tool_call", arg: tools.join(", ") };
    if (firstText !== undefined && firstText.length > 0) return { kind: "text_delta", arg: firstText };
    return null;
  }
  if (type === "result") {
    const ok = root["subtype"] !== "error_during_execution";
    const durationMs = typeof root["duration_ms"] === "number" ? (root["duration_ms"] as number) : undefined;
    return {
      kind: ok ? "done" : "failed",
      arg: typeof root["result"] === "string" ? (root["result"] as string) : undefined,
      seconds: durationMs === undefined ? undefined : Math.round(durationMs / 100) / 10,
      turns: typeof root["num_turns"] === "number" ? (root["num_turns"] as number) : 0,
    };
  }
  return null;
}

/** 用户输入 → stdin 帧（纯函数，可测）：stream-json 输入契约的 user 消息形态。 */
export function buildUserFrame(text: string): string {
  return JSON.stringify({
    type: "user",
    message: { role: "user", content: [{ type: "text", text }] },
  });
}

export function createClaudeSession(spec: SessionSpec, cwd?: string): SessionAdapter {
  let onEvent: (ev: SessionEvent) => void = () => {};
  let child: ReturnType<typeof spawn> | null = null;
  let buffer = "";
  let disposed = false;

  const emit = (ev: SessionEvent) => {
    if (!disposed) onEvent(ev);
  };

  return {
    start(cb) {
      onEvent = cb;
      const argList = [
        ...splitArgs(spec.args),
        ...claudePermissionArgs(tuningString("agent", "permissionMode", "acceptEdits")),
      ];
      // claude 在 Windows 是 .cmd 垫片，必须过 cmd /c（与一次性通道同形态，runCli 实测结论）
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
          const ev = parseClaudeSessionLine(line);
          if (ev) emit(ev);
        }
      });
      child.stderr!.setEncoding("utf8");
      child.stderr!.on("data", () => { /* 噪声忽略；失败由 close/error 显形 */ });
      child.on("error", (err) => {
        emit({ kind: "failed", arg: err.message });
      });
      child.on("close", (code) => {
        // 进程死而回合未完 = 边界失败（ADR-0018 硬规则 1：每回合恰好一个终态）
        if (!disposed) emit({ kind: "failed", arg: `claude 进程退出（code ${code ?? "?"}）` });
      });
    },
    prompt(text) {
      try {
        child?.stdin?.write(buildUserFrame(text) + "\n");
      } catch (err) {
        emit({ kind: "failed", arg: `stdin 写入失败：${String(err)}` });
      }
    },
    respondPermission() { /* claude 权限走 CLI 参数（acceptEdits 等），无会话内权限请求 */ },
    dispose() {
      if (disposed) return;
      onEvent({ kind: "cancelled" }); // 先上抛终态再落闩（emit 会拦 disposed 后的事件）
      disposed = true;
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
