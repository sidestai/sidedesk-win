import type { AgentEvent, ChannelRunResult } from "../channels/cli.ts";
import { resolveProvider } from "./providers.ts";
import { profileFor, type LlmCallParams } from "./params.ts";
import { recordLlmCall } from "../observability/calllog.ts";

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
  /** 覆盖场景参数档字段（默认取 SCENE_PROFILES.chat） */
  params?: Partial<LlmCallParams>;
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

/** 解析末帧 usage（stream_options.include_usage 开启时返回）；无则 undefined。 */
export function parseUsageLine(line: string): { prompt_tokens?: number; completion_tokens?: number; total_tokens?: number } | undefined {
  const t = (line ?? "").trim();
  if (!t.startsWith("data: ")) return undefined;
  try {
    const root = JSON.parse(t.slice(6)) as { usage?: { prompt_tokens?: number; completion_tokens?: number; total_tokens?: number } };
    return root.usage ?? undefined;
  } catch {
    return undefined;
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
  // 自定义模型（#71）：不在提供商表内，但提供了 baseUrl + model 时放行（用户自建端点）
  if (provider === null && !(cfg.baseUrl && cfg.model)) {
    onEvent({ kind: "failed", arg: `unknown chat provider: ${cfg.provider}` });
    return { ok: false, result: "", seconds: elapsed(started) };
  }
  const baseUrl = (cfg.baseUrl ?? provider!.baseUrl).replace(/\/$/, "");
  const model = cfg.model ?? provider!.defaultModel;

  // 场景参数档（#69）：chat 关思考 + 温度/上限按场景固化，可被调用方覆盖
  const params = profileFor("chat", cfg.params);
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
        stream_options: { include_usage: true }, // 末帧带 usage，供调用记录
        ...params,
        messages: [{ role: "user", content: prompt }],
      }),
      signal,
    });
    if (!resp.ok || resp.body === null) {
      const detail = await resp.text().catch(() => "");
      recordLlmCall({ scene: "chat", provider: cfg.provider, model, params, promptChars: prompt.length,
        answerChars: 0, ms: Date.now() - started, ok: false, error: `HTTP ${resp.status} ${detail.slice(0, 120)}` });
      onEvent({ kind: "failed", arg: `HTTP ${resp.status} ${detail.slice(0, 120)}` });
      return { ok: false, result: "", seconds: elapsed(started) };
    }

    let full = "";
    let pending = "";
    let usage: Record<string, number> | undefined;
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
        if (delta === null) {
          // 末帧 usage（stream_options.include_usage）
          const u = parseUsageLine(line);
          if (u !== undefined) usage = u as unknown as Record<string, number>;
          continue;
        }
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
    recordLlmCall({ scene: "chat", provider: cfg.provider, model, params, promptChars: prompt.length,
      answerChars: full.length, ms: Date.now() - started, ok: true, usage });
    return { ok: true, result: full, seconds: elapsed(started) };
  } catch (err) {
    recordLlmCall({ scene: "chat", provider: cfg.provider, model, params, promptChars: prompt.length,
      answerChars: 0, ms: Date.now() - started, ok: false, error: (err as Error).message });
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
