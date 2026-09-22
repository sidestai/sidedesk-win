import { spawn } from "node:child_process";
import { buildNotification, buildRequest, parseLine } from "../jsonrpc.ts";
import { killTree, type AgentEvent, type ChannelRunResult } from "./cli.ts";

/**
 * ACP 通道（Agent Client Protocol，newline-delimited JSON-RPC 2.0）：
 * initialize → initialized → session/new → session/prompt → 订阅 session/update 进度 → prompt 响应即完成。
 * 会话字段按 agentclientprotocol.com 常见形态防御式解析（agent_message_chunk / tool_call / plan）。
 */
export async function runAcp(
  command: string,
  args: string,
  task: string,
  onEvent: (ev: AgentEvent) => void,
  signal?: AbortSignal,
  env?: Record<string, string>,
): Promise<ChannelRunResult> {
  // ACP 适配器多为 npx 形态（cmd /c npx -y pkg）——注册表 args 已含完整垫片参数
  const argList = args.trim().length === 0 ? [] : args.split(" ").filter((a) => a.length > 0);
  const child = spawn(command, argList, { stdio: ["pipe", "pipe", "pipe"], windowsHide: true, env: { ...process.env, ...env } });
  const started = Date.now();
  let nextId = 1;

  return await new Promise<ChannelRunResult>((resolve) => {
    let buffer = "";
    let sessionId: string | undefined;
    let finalText = "";
    const messageChunks: string[] = [];
    const pending = new Map<number, (result: unknown, error?: unknown) => void>();

    const finish = (ok: boolean, result: string) => {
      signal?.removeEventListener("abort", onAbort);
      try { child.stdin.end(); } catch { /* 已关 */ }
      killTree(child.pid);
      resolve({ ok, result, seconds: elapsed(started) });
    };
    const onAbort = () => {
      onEvent({ kind: "cancelled", seconds: elapsed(started) });
      finish(false, "");
    };
    signal?.addEventListener("abort", onAbort);

    const send = (line: string) => {
      try { child.stdin.write(line + "\n"); } catch { /* 会话已死 */ }
    };
    const request = (method: string, params?: unknown): Promise<unknown> =>
      new Promise((res) => {
        const id = nextId++;
        pending.set(id, (result, error) => res(error ?? result));
        send(buildRequest(id, method, params));
      });

    const start = async () => {
      onEvent({ kind: "started" });
      await request("initialize", {
        protocolVersion: 1,
        clientCapabilities: {},
        clientInfo: { name: "sidedesk-gateway", version: "0.1.0" },
      });
      send(buildNotification("initialized"));
      const newSession = (await request("session/new", { cwd: process.cwd() })) as
        | { sessionId?: string }
        | undefined;
      sessionId = newSession?.sessionId;
      // 不 await：prompt 的响应经下方行循环解析（进度通知先于响应到达）
      void request("session/prompt", { sessionId, prompt: task }).then((result) => {
        const stop = result as { stopReason?: string } | undefined;
        finalText = messageChunks.join("").trim();
        onEvent({ kind: "done", arg: finalText.slice(0, 80) || stop?.stopReason, seconds: elapsed(started) });
        finish(true, finalText);
      });
    };
    void start().catch((err) => {
      onEvent({ kind: "failed", arg: String(err) });
      finish(false, "");
    });

    child.stdout.setEncoding("utf8");
    child.stdout.on("data", (chunk: string) => {
      buffer += chunk;
      let idx: number;
      while ((idx = buffer.indexOf("\n")) >= 0) {
        const line = buffer.slice(0, idx);
        buffer = buffer.slice(idx + 1);
        handleMessage(line);
      }
    });
    child.stderr.setEncoding("utf8");
    child.stderr.on("data", () => { /* 适配器日志噪声忽略 */ });
    child.on("close", () => {
      onEvent({ kind: "failed", seconds: elapsed(started) });
      finish(false, "");
    });
    child.on("error", (err) => {
      onEvent({ kind: "failed", arg: err.message });
      finish(false, "");
    });

    function handleMessage(line: string): void {
      const msg = parseLine(line);
      if (msg === null) return;
      if (msg.kind === "response" && msg.id !== undefined) {
        pending.get(msg.id)?.(msg.result, msg.error);
        pending.delete(msg.id);
        return;
      }
      if (msg.kind === "notification" && msg.method === "session/update") {
        const ev = mapSessionUpdate(msg.params);
        if (ev) onEvent(ev);
      }
      // session/idle / request_permission 等 v1 忽略（permission 需求由 agent 自身策略兜底）
    }

    function mapSessionUpdate(params: unknown): AgentEvent | null {
      const update = (params as { update?: Record<string, unknown> } | undefined)?.update;
      if (update === undefined) return null;
      const kind = update["sessionUpdate"] ?? update["kind"];
      if (kind === "agent_message_chunk") {
        const content = update["content"] as { text?: string } | undefined;
        const text = content?.text;
        if (text === undefined) return null;
        messageChunks.push(text);
        return { kind: "thinking", arg: truncate(text) };
      }
      if (kind === "tool_call") {
        const raw = update["rawInput"] as { cmd?: string } | undefined;
        const title = update["title"] as string | undefined;
        return { kind: "tool", arg: title ?? raw?.cmd ?? "tool" };
      }
      if (kind === "plan") return { kind: "thinking", arg: truncate(JSON.stringify(update["plan"])) };
      return null;
    }
  });
}

function truncate(s: string, max = 80): string {
  const t = s.replace(/[\r\n]+/g, " ").trim();
  return t.length <= max ? t : t.slice(0, max) + "…";
}

function elapsed(startMs: number): number {
  return Math.round((Date.now() - startMs) / 100) / 10;
}
