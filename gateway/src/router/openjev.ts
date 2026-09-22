import type { JevAdapter } from "./classifier.ts";

/**
 * OpenJev 适配器（#69，替换原内置 NanoJev 打分器）：
 * OpenJev 是 Jev 的**线路兼容开源实现**（复刻 API 契约，非闭源权重），标准契约：
 *   POST /v1/systemone  { state, model, questions:[{ id, type:"choice", options:[{label}] }] }
 *   → { answers:[{ id, choice | scores/probabilities ... }], usage }
 *   题型：choice（分类）/ score（有序评分）/ noul（是否概率）；置信度 ∝ 1 − H(p)/lnK
 * 兼容实现众多（razorback16/openjev、ekzhang/openjev-sglang、daseinlabs/open-jev、TS 版…），
 * 响应字段各略有差异 → 本适配器做**防御式解析**（choice / label / option 与
 * confidence / probability / probabilities 均兼容）。
 * 端点为外部服务（本地守护进程或自建/托管），边车不引入任何模型体积。
 *
 * 启用：OPENJEV_ENDPOINT（如 http://127.0.0.1:8080 / http://127.0.0.1:3001）；
 * 可选 OPENJEV_API_KEY、OPENJEV_MODEL。未配置则跳过该级（链上自动降级到 LLM/正则）。
 */

export interface OpenJevOptions {
  endpoint: string;
  apiKey?: string;
  model?: string;
  fetchImpl?: typeof fetch;
  timeoutMs?: number;
}

export interface OpenJevAnswer {
  label: string;
  confidence: number;
}

export function createOpenJevAdapter(opts: OpenJevOptions): JevAdapter {
  const base = opts.endpoint.replace(/\/$/, "");
  const doFetch = opts.fetchImpl ?? fetch;
  const timeoutMs = opts.timeoutMs ?? 2000; // 决策层应毫秒级；超时即降级

  return {
    async decide(state, question, options) {
      const ac = new AbortController();
      const timer = setTimeout(() => ac.abort(), timeoutMs);
      try {
        const resp = await doFetch(`${base}/v1/systemone`, {
          method: "POST",
          headers: {
            "Content-Type": "application/json",
            ...(opts.apiKey ? { Authorization: `Bearer ${opts.apiKey}` } : {}),
          },
          body: JSON.stringify({
            state,
            model: opts.model ?? "openjev",
            questions: [
              {
                id: "route",
                type: "choice",
                question,
                options: options.map((label) => ({ label })),
              },
            ],
          }),
          signal: ac.signal,
        });
        if (!resp.ok) return null;
        return parseOpenJevResponse(await resp.json(), options[0] ?? "chat");
      } finally {
        clearTimeout(timer);
      }
    },
  };
}

/**
 * 从 OpenJev 响应中提取 (label, confidence)——兼容各实现字段差异：
 * answers[0] 可为 { choice } / { label } / { option } / { optionIndex }；
 * 置信度取 confidence / probability；或从 probabilities / scores 分布按 1−H(p)/lnK 折算。
 */
export function parseOpenJevResponse(raw: unknown, fallbackLabel: string): OpenJevAnswer | null {
  if (typeof raw !== "object" || raw === null) return null;
  const answers = (raw as { answers?: unknown }).answers;
  if (!Array.isArray(answers) || answers.length === 0) return null;
  const first = answers[0];
  if (typeof first !== "object" || first === null) return null;
  const a = first as Record<string, unknown>;

  const label =
    (typeof a["choice"] === "string" && a["choice"]) ||
    (typeof a["label"] === "string" && a["label"]) ||
    (typeof a["option"] === "string" && a["option"]) ||
    null;
  if (label === null) return null;

  const direct = a["confidence"] ?? a["probability"];
  if (typeof direct === "number") return { label, confidence: clamp01(direct) };

  const dist = a["probabilities"] ?? a["scores"];
  if (Array.isArray(dist) && dist.length > 1) {
    const p = dist.filter((x): x is number => typeof x === "number");
    if (p.length > 1) return { label, confidence: shannonConfidence(p) };
  }
  // 未给分布：信任决策层（与官方语义一致——类型化答案即结论）
  return { label: label === "" ? fallbackLabel : label, confidence: 1 };
}

/** 香农熵置信度：1 − H(p)/ln K（OpenJev 文档口径；均匀分布→0，one-hot→1）。 */
export function shannonConfidence(probabilities: number[]): number {
  const total = probabilities.reduce((s, x) => s + Math.max(0, x), 0);
  if (total <= 0) return 0;
  const p = probabilities.map((x) => Math.max(0, x) / total).filter((x) => x > 0);
  if (p.length <= 1) return 1;
  const h = -p.reduce((s, x) => s + x * Math.log(x), 0);
  const norm = Math.log(probabilities.filter((x) => x > 0).length);
  return norm <= 0 ? 1 : clamp01(1 - h / norm);
}

function clamp01(x: number): number {
  return Math.max(0, Math.min(1, x));
}

/** 从环境变量构建：未配置 OPENJEV_ENDPOINT 返回 null（该级跳过）。 */
export function openJevFromEnv(env: NodeJS.ProcessEnv = process.env): JevAdapter | null {
  const endpoint = env["OPENJEV_ENDPOINT"];
  if (endpoint === undefined || endpoint.trim().length === 0) return null;
  return createOpenJevAdapter({
    endpoint: endpoint.trim(),
    apiKey: env["OPENJEV_API_KEY"] ?? undefined,
    model: env["OPENJEV_MODEL"] ?? undefined,
  });
}
