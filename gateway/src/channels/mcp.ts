import { spawn } from "node:child_process";
import { buildNotification, buildRequest, parseLine } from "../jsonrpc.ts";
import { killTree, type AgentEvent, type ChannelRunResult } from "./cli.ts";

/**
 * MCP 通道（通用 stdio 客户端，JSON-RPC 2.0 换行分隔）：initialize → tools/list → tools/call。
 * v1 无注册表绑定 agent（claude 按用户约束仅 CLI）；作为固化的通用预留通道存在，
 * 任何以 MCP server 形态提供的编码 agent 接入时只需在注册表补一行 mcp 通道。
 */
export async function runMcp(
  command: string,
  args: string,
  task: string,
  onEvent: (ev: AgentEvent) => void,
  signal?: AbortSignal,
  env?: Record<string, string>,
): Promise<ChannelRunResult> {
  const argList = args.trim().length === 0 ? [] : args.split(" ").filter((a) => a.length > 0);
  const child = spawn(command, argList, { stdio: ["pipe", "pipe", "pipe"], windowsHide: true, env: { ...process.env, ...env } });
  const started = Date.now();
  let nextId = 1;

  return await new Promise<ChannelRunResult>((resolve) => {
    let buffer = "";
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

    const request = (method: string, params?: unknown): Promise<unknown> =>
      new Promise((res) => {
        const id = nextId++;
        pending.set(id, (result, error) => res(error ?? result));
        child.stdin.write(buildRequest(id, method, params) + "\n");
      });

    const run = async () => {
      onEvent({ kind: "started" });
      await request("initialize", {
        protocolVersion: "2025-06-18",
        capabilities: {},
        clientInfo: { name: "sidedesk-gateway", version: "0.1.0" },
      });
      child.stdin.write(buildNotification("notifications/initialized") + "\n");
      const tools = (await request("tools/list", {})) as { tools?: Array<{ name: string; description?: string }> } | undefined;
      // 通用约定：优先名字含 chat/prompt/task/agent 的工具，否则取第一个
      const list = tools?.tools ?? [];
      const tool =
        list.find((t) => /chat|prompt|task|agent/i.test(t.name)) ?? list[0];
      if (tool === undefined) {
        onEvent({ kind: "failed", arg: "no tools exposed" });
        finish(false, "");
        return;
      }
      const call = (await request("tools/call", {
        name: tool.name,
        arguments: { prompt: task, task },
      })) as { content?: Array<{ type: string; text?: string }> } | undefined;
      const text = (call?.content ?? [])
        .filter((c) => c.type === "text" && c.text !== undefined)
        .map((c) => c.text)
        .join("\n");
      onEvent({ kind: "done", arg: truncate(text), seconds: elapsed(started) });
      finish(true, text);
    };
    void run().catch((err) => {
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
        const msg = parseLine(line);
        if (msg?.kind === "response" && msg.id !== undefined) {
          pending.get(msg.id)?.(msg.result, msg.error);
          pending.delete(msg.id);
        }
        // MCP 进度通知（notifications/progress）v1 不细化映射
      }
    });
    child.on("close", () => finish(false, ""));
    child.on("error", (err) => {
      onEvent({ kind: "failed", arg: err.message });
      finish(false, "");
    });
  });
}

function truncate(s: string, max = 80): string {
  const t = s.replace(/[\r\n]+/g, " ").trim();
  return t.length <= max ? t : t.slice(0, max) + "…";
}

function elapsed(startMs: number): number {
  return Math.round((Date.now() - startMs) / 100) / 10;
}
