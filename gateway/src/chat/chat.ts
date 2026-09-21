import type { AgentEvent, ChannelRunResult } from "../channels/cli.ts";
import { resolveProvider } from "./providers.ts";

/**
 * Chat 路径（#69）：内部装配上下文 → 直连 LLM API（OpenAI 兼容，SSE 流式）。
 * 与 agent 路径的分工：chat 用我们拼接的上下文（记忆召回 + 工程物料）；
 * 执行/开发任务走 claude CLI（其自带记忆，不注入）。零依赖：Node 全局 fetch。
 */

export interface ChatConfig {
  provider: string;
  apiKey: string;
  /** 覆盖默认模型（缺省用 provider 表默认，deepseek → deepseek-flash） */
  model?: string;
  /** 覆盖基址（自建/代理端点） */
  baseUrl?: string;
}

/** 解析一行 OpenAI 兼容 SSE：返回增量文本；[DONE]/空行/非内容帧返回 null（纯函数可测）。 */
export function parseChatSseLine(line: string): string | null {
  const t = (line ?? "").trim();
  if (t.length === 0 || t === "data: [DONE]") return null;
  if (!t.startsWith("data: ")) return null;
  try {
    const root = JSON.parse(t.slice(6)) as {
      choices?: Array<{ delta?: { content?: string } }>;
    };
    const delta = root.choices?.[0]?.delta?.content;
    return typeof delta === "string" && delta.length > 0 ? delta : null;
  } catch {
    return null;
  }
}

/** 流式增量上报节流：累积到阈值或遇到句末标点才发事件（避免事件刷屏）。 */
export function shouldEmitChunk(pending: string, threshold = 60): boolean {
  return pending.length >= threshold || /[。！？\n]$/.test(pending);
}

/**
 * 发起一次 chat 补全：SSE 流式接收，增量经 onEvent(thinking) 上报，完成时 done(result)。
 * 返回与 agent 通道一致的 ChannelRunResult（复用 job/SSE 基建）。
 */
export async function runChat(
  cfg: ChatConfig,
  prompt: string,
  onEvent: (ev: AgentEvent) => void,
  signal?: AbortSignal,
): Promise<ChannelRunResult> {
  const started = Date.now();
  const provider = resolveProvider(cfg.provider);
  if (provider === null) {
    onEvent({ kind: "failed", arg: `unknown chat provider: ${cfg.provider}` });
    return { ok: false, result: "", seconds: elapsed(started) };
  }
  const baseUrl = (cfg.baseUrl ?? provider.baseUrl).replace(/\/$/, "");
  const model = cfg.model ?? provider.defaultModel;

  onEvent({ kind: "started" });
  try {
    const resp = await fetch(`${baseUrl}/chat/completions`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        Authorization: `Bearer ${cfg.apiKey}`,
      },
      body: JSON.stringify({
        model,
        stream: true,
        messages: [{ role: "user", content: prompt }],
      }),
      signal,
    });
    if (!resp.ok || resp.body === null) {
      const detail = await resp.text().catch(() => "");
      onEvent({ kind: "failed", arg: `HTTP ${resp.status} ${detail.slice(0, 120)}` });
      return { ok: false, result: "", seconds: elapsed(started) };
    }

    let full = "";
    let pending = "";
    const reader = resp.body.getReader();
    const decoder = new TextDecoder();
    let buffer = "";
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      let idx: number;
      while ((idx = buffer.indexOf("\n")) >= 0) {
        const line = buffer.slice(0, idx);
        buffer = buffer.slice(idx + 1);
        const delta = parseChatSseLine(line);
        if (delta === null) continue;
        full += delta;
        pending += delta;
        if (shouldEmitChunk(pending)) {
          onEvent({ kind: "thinking", arg: pending.trim() });
          pending = "";
        }
      }
    }
    if (pending.trim().length > 0) onEvent({ kind: "thinking", arg: pending.trim() });
    onEvent({ kind: "done", arg: truncate(full), seconds: elapsed(started) });
    return { ok: true, result: full, seconds: elapsed(started) };
  } catch (err) {
    onEvent({ kind: "failed", arg: (err as Error).message });
    return { ok: false, result: "", seconds: elapsed(started) };
  }
}

function truncate(s: string, max = 80): string {
  const t = s.replace(/[\r\n]+/g, " ").trim();
  return t.length <= max ? t : t.slice(0, max) + "…";
}

function elapsed(startMs: number): number {
  return Math.round((Date.now() - startMs) / 100) / 10;
}
