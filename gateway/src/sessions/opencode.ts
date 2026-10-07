/**
 * opencode 交互会话适配器（#363 批 2）：`opencode serve` 的 HTTP + SSE 协议。
 * 启动：spawn serve，从 stderr 解析 "listening on http://127.0.0.1:PORT" 取端口；
 * 建会话：POST /session → id（ses_ 前缀，作 session_init 的 arg）；
 * 送输入：POST /session/{id}/prompt_async，body {parts:[{type:"text",text}]} → 204；
 * 事件：GET /event SSE（data: {json} 帧，信封 {id:"evt_...",type,properties}）。
 * TextPart/ReasoningPart 的 text 是**累计**全文，按 part id 记已转发长度自算增量；
 * session.idle = 终态。dispose：DELETE /session/{id} + killTree。
 */
import { spawn } from "node:child_process";
import { killTree } from "../channels/cli.ts";
import type { SessionAdapter, SessionEvent, SessionSpec } from "./types.ts";

/**
 * opencode SSE data 行 → 会话事件（纯函数，可测）。
 * textLens 注入调用方的 part id → 已转发长度映射（TextPart.text 为累计全文，自算增量）。
 * 映射：message.part.updated 的 text/reasoning/tool 三种 Part → text_delta/thinking/tool_call；
 * session.idle → done；其余事件返回 null。
 */
export function parseOpencodeBusEvent(raw: string, textLens: Map<string, number>): SessionEvent | null {
  const t = (raw ?? "").trim();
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
  if (type === "session.idle") return { kind: "done" };
  if (type !== "message.part.updated") return null;
  const props = root["properties"] as Record<string, unknown> | undefined;
  const part = props?.["part"] as Record<string, unknown> | undefined;
  if (part === undefined) return null;
  const partType = part["type"];
  if (partType === "text" || partType === "reasoning") {
    const id = part["id"];
    const full = part["text"];
    if (typeof id !== "string" || typeof full !== "string") return null;
    const prev = textLens.get(id) ?? 0;
    const delta = full.slice(prev);
    textLens.set(id, full.length);
    if (delta.length === 0) return null;
    return { kind: partType === "text" ? "text_delta" : "thinking", arg: delta };
  }
  if (partType === "tool") {
    // 工具 Part 的 state 变更会反复触发 updated：按 part id 去重，只在首见时报一次
    const id = part["id"];
    const name = part["tool"];
    if (typeof id !== "string" || typeof name !== "string") return null;
    const lensKey = `tool:${id}`;
    if (textLens.has(lensKey)) return null;
    textLens.set(lensKey, 1);
    return { kind: "tool_call", arg: name };
  }
  return null;
}

/** SSE data: 行前缀剥离（纯函数）：`data: {...}` → `{...}`；非 data 行返回 null。 */
export function stripSseData(line: string): string | null {
  const t = (line ?? "").trim();
  if (!t.startsWith("data:")) return null;
  const payload = t.slice(5).trim();
  return payload.length > 0 ? payload : null;
}

/** 用户输入 → prompt_async 请求体（纯函数，可测）。契约：parts 数组 TextPartInput（OpenAPI 实测）。 */
export function buildOpencodePromptBody(text: string): string {
  return JSON.stringify({ parts: [{ type: "text", text }] });
}

/** 从 opencode serve 的 stderr 输出中解析监听端口（纯函数）：`listening on http://127.0.0.1:PORT`。 */
export function parseOpencodeListenPort(stderrChunk: string): number | null {
  const m = /listening on http:\/\/127\.0\.0\.1:(\d+)/.exec(stderrChunk ?? "");
  return m === null ? null : Number.parseInt(m[1]!, 10);
}

export function createOpencodeSession(spec: SessionSpec, cwd?: string): SessionAdapter {
  let onEvent: (ev: SessionEvent) => void = () => {};
  let child: ReturnType<typeof spawn> | null = null;
  let disposed = false;
  let turnOpen = false;
  let baseUrl = "";
  let sessionSid = "";
  let sseAbort: AbortController | null = null;
  const textLens = new Map<string, number>();

  const emit = (ev: SessionEvent) => {
    if (!disposed) onEvent(ev);
  };

  const finishTurn = (ev: SessionEvent) => {
    if (!turnOpen) return;
    turnOpen = false;
    emit(ev);
  };

  const httpHeaders: Record<string, string> = { "content-type": "application/json" };
  if (process.env.OPENCODE_SERVER_PASSWORD !== undefined && process.env.OPENCODE_SERVER_PASSWORD.length > 0)
    httpHeaders["x-opencode-password"] = process.env.OPENCODE_SERVER_PASSWORD;

  async function bootstrap(): Promise<void> {
    try {
      const res = await fetch(`${baseUrl}/session`, {
        method: "POST",
        headers: httpHeaders,
        body: JSON.stringify({}),
      });
      if (!res.ok) {
        finishTurn({ kind: "failed", arg: `opencode 建会话失败（HTTP ${res.status}）` });
        return;
      }
      const body = (await res.json()) as Record<string, unknown>;
      const id = body["id"];
      if (typeof id !== "string" || id.length === 0) {
        finishTurn({ kind: "failed", arg: "opencode 建会话响应缺 id" });
        return;
      }
      sessionSid = id;
      emit({ kind: "session_init", arg: id });
      void consumeSse();
    } catch (err) {
      finishTurn({ kind: "failed", arg: `opencode 建会话异常：${String(err)}` });
    }
  }

  async function consumeSse(): Promise<void> {
    sseAbort = new AbortController();
    try {
      const res = await fetch(`${baseUrl}/event`, { headers: httpHeaders, signal: sseAbort.signal });
      if (!res.ok || res.body === null) {
        finishTurn({ kind: "failed", arg: `opencode 事件流失败（HTTP ${res.status}）` });
        return;
      }
      const reader = res.body.getReader();
      const decoder = new TextDecoder();
      let buf = "";
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        buf += decoder.decode(value, { stream: true });
        let idx: number;
        while ((idx = buf.indexOf("\n")) >= 0) {
          const line = buf.slice(0, idx);
          buf = buf.slice(idx + 1);
          const payload = stripSseData(line);
          if (payload === null) continue;
          const ev = parseOpencodeBusEvent(payload, textLens);
          if (ev === null) continue;
          if (ev.kind === "done") finishTurn(ev);
          else emit(ev);
        }
      }
      if (!disposed) finishTurn({ kind: "failed", arg: "opencode 事件流断开" });
    } catch (err) {
      if (!disposed) finishTurn({ kind: "failed", arg: `opencode 事件流异常：${String(err)}` });
    }
  }

  return {
    start(cb) {
      onEvent = cb;
      // opencode 在 Windows 是 npm .cmd 垫片，过 cmd /c；stderr 打 listening 行，stdout 不用
      const args = splitArgs(spec.args);
      child = spawn("cmd.exe", ["/c", spec.command, ...args], {
        stdio: ["ignore", "pipe", "pipe"],
        windowsHide: true,
        cwd,
        env: { ...process.env },
      });
      let stderrBuf = "";
      let bootstrapped = false;
      child.stderr!.setEncoding("utf8");
      child.stderr!.on("data", (chunk: string) => {
        stderrBuf += chunk;
        if (bootstrapped) return;
        const port = parseOpencodeListenPort(stderrBuf);
        if (port === null) return;
        bootstrapped = true;
        baseUrl = `http://127.0.0.1:${port}`;
        void bootstrap();
      });
      child.on("error", (err) => {
        finishTurn({ kind: "failed", arg: err.message });
      });
      child.on("close", (code) => {
        sseAbort?.abort();
        if (!disposed) finishTurn({ kind: "failed", arg: `opencode serve 退出（code ${code ?? "?"}）` });
      });
    },
    prompt(text) {
      turnOpen = true;
      if (sessionSid.length === 0) {
        finishTurn({ kind: "failed", arg: "opencode 会话尚未就绪" });
        return;
      }
      void (async () => {
        try {
          const res = await fetch(`${baseUrl}/session/${sessionSid}/prompt_async`, {
            method: "POST",
            headers: httpHeaders,
            body: buildOpencodePromptBody(text),
          });
          if (!res.ok) {
            const body = await res.text().catch(() => "");
            finishTurn({ kind: "failed", arg: `opencode prompt 失败（HTTP ${res.status}）${body.slice(0, 120)}` });
          }
          // 204 = 已受理；终态等 session.idle
        } catch (err) {
          finishTurn({ kind: "failed", arg: `opencode prompt 异常：${String(err)}` });
        }
      })();
    },
    respondPermission() { /* opencode 权限走 serve 会话自身策略，无会话内权限请求 */ },
    dispose() {
      if (disposed) return;
      onEvent({ kind: "cancelled" }); // 先上抛终态再落闩
      disposed = true;
      turnOpen = false;
      sseAbort?.abort();
      if (sessionSid.length > 0) {
        void fetch(`${baseUrl}/session/${sessionSid}`, { method: "DELETE", headers: httpHeaders }).catch(() => {});
      }
      const c = child;
      child = null;
      killTree(c?.pid);
    },
  };
}

function splitArgs(args: string): string[] {
  return args.trim().length === 0 ? [] : args.split(" ").filter((a) => a.length > 0);
}
