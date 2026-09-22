import type { JevAdapter } from "./classifier.ts";

/**
 * Jev（TypeSafe System One）HTTP 适配器：本地守护进程形态（如 jev_server 127.0.0.1:4319）。
 * Jev 是决策层模型——输入 state + 问题 + 选项 → 返回类型化 Choice + 置信概率（不生成文本）。
 * 通过环境变量启用：JEV_ENDPOINT（如 http://127.0.0.1:4319）；未配置返回 null（三级链自动跳过）。
 *
 * ⚠️ 请求/响应的字段名按社区集成（jev-codex-router 等）的常见形态实现，属防御式解析：
 * 官方 SDK/本地服务的确切契约待接入时对齐（适配器接口不变，只改本文件）。
 */

export interface JevHttpOptions {
  endpoint: string;
  /** 覆盖请求路径（默认 /decide） */
  path?: string;
  fetchImpl?: typeof fetch;
  timeoutMs?: number;
}

export function createJevAdapter(opts: JevHttpOptions): JevAdapter {
  const base = opts.endpoint.replace(/\/$/, "");
  const path = opts.path ?? "/decide";
  const doFetch = opts.fetchImpl ?? fetch;
  const timeoutMs = opts.timeoutMs ?? 1500; // 决策层应在毫秒级；超时即降级

  return {
    async decide(state, question, options) {
      const ac = new AbortController();
      const timer = setTimeout(() => ac.abort(), timeoutMs);
      try {
        const resp = await doFetch(`${base}${path}`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ state, question, options }),
          signal: ac.signal,
        });
        if (!resp.ok) return null;
        return parseJevResponse(await resp.json());
      } finally {
        clearTimeout(timer);
      }
    },
  };
}

/** 从 Jev 响应中提取 (label, confidence)：兼容 label/choice/answer 与 confidence/probability/score 字段名。 */
export function parseJevResponse(raw: unknown): { label: string; confidence: number } | null {
  if (typeof raw !== "object" || raw === null) return null;
  const o = raw as Record<string, unknown>;
  const label =
    (typeof o["label"] === "string" && o["label"]) ||
    (typeof o["choice"] === "string" && o["choice"]) ||
    (typeof o["answer"] === "string" && o["answer"]) ||
    null;
  if (label === null) return null;
  const confRaw = o["confidence"] ?? o["probability"] ?? o["score"];
  const confidence = typeof confRaw === "number" ? confRaw : 1; // 未给置信度视为确定（信任决策层）
  return { label, confidence: Math.max(0, Math.min(1, confidence)) };
}

/** 从环境变量构建适配器：未配置 JEV_ENDPOINT 返回 null。 */
export function jevFromEnv(env: NodeJS.ProcessEnv = process.env): JevAdapter | null {
  const endpoint = env["JEV_ENDPOINT"];
  if (endpoint === undefined || endpoint.trim().length === 0) return null;
  return createJevAdapter({ endpoint: endpoint.trim(), path: env["JEV_PATH"] ?? undefined });
}
