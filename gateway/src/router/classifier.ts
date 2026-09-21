import { classify as regexClassify, looksLikeTask, stripPrefix, type TaskMode } from "../router.ts";
import { CHAT_PROVIDERS, DEFAULT_CHAT_PROVIDER, resolveProvider } from "../chat/providers.ts";
import { profileFor } from "../chat/params.ts";
import { recordLlmCall } from "../observability/calllog.ts";
import { readPrompt, tuningNumber } from "../config/resources.ts";

/**
 * 任务分类四级链（#69）：**JEV → OpenJev → deepseek-flash → 正则**。
 * - JEV（TypeSafe System One 官方）：仅在客户具备 Codex/OpenAI 时启用（宿主/服务层门控）。
 * - OpenJev（Jev 线路兼容开源实现，外部服务）：本地守护进程/自建端点，边车零模型体积；
 *   未配置端点则该级跳过。原内置 NanoJev 打分器已移除（用户定向：改用 OpenJev）。
 * - LLM：deepseek-flash（chat 密钥已在手）单 token 判定。
 * - 正则：确定性兜底（离线/无密钥时仍可用）。
 * 每级失败或低置信自动降级；返回 source 供观测。
 */

export interface ClassifyInput {
  text: string;
  installedIds: string[];
}

export interface ClassifyResult {
  mode: TaskMode;
  source: "jev" | "openjev" | "llm" | "regex";
  confidence?: number;
}

/** Jev 适配器接口：接入方式（官方 API / 本地守护进程 / MCP）由实现决定，此处只约定语义。 */
export interface JevAdapter {
  decide(state: string, question: string, options: string[]): Promise<{ label: string; confidence: number } | null>;
}

export interface ClassifyDeps {
  /** 官方 JEV（仅客户具备 Codex/OpenAI 时注入；缺省跳过该级） */
  jev?: JevAdapter | null;
  /** OpenJev（Jev 线路兼容开源实现，外部服务；未配置端点传 null 即跳过该级） */
  openjev?: JevAdapter | null;
  /** chat 凭据（用于 LLM 分类；缺省时跳过该级） */
  chat?: { provider: string; apiKey: string; model?: string; baseUrl?: string } | null;
  /** 置信度阈值：低于此值视为不确定，降级到下一级（Jev 返回完整概率分布） */
  confidenceThreshold?: number;
  /** 测试注入：覆盖 fetch */
  fetchImpl?: typeof fetch;
}

const CLASSIFY_QUESTION = "这段语音文本应该由谁来处理？";
const OPTION_CHAT = "chat";
const OPTION_AGENT = "agent";
const OPTION_PASTE = "paste"; // #80：普通听写——原样交回宿主粘贴，不问答不执行

/**
 * 三级分类：逐级尝试，任一给出确定结果即返回；全部失效落到正则。
 */
export async function classifyTask(input: ClassifyInput, deps: ClassifyDeps = {}): Promise<ClassifyResult> {
  const task = stripPrefix(input.text);
  if (task.length === 0) return { mode: "paste", source: "regex" };
  const threshold = deps.confidenceThreshold ?? tuningNumber("classify", "confidenceThreshold", 0.6);
  // 「任务」前缀=强制路由口令：选项集不含 PASTE（#80）
  const forced = looksLikeTask(input.text);
  const options = forced ? [OPTION_CHAT, OPTION_AGENT] : [OPTION_CHAT, OPTION_AGENT, OPTION_PASTE];
  const state = buildState(task, input.installedIds);

  // ① 官方 JEV：仅当客户具备 Codex/OpenAI（由调用方门控是否注入）
  if (deps.jev != null) {
    try {
      const out = await deps.jev.decide(state, CLASSIFY_QUESTION, options);
      if (out !== null && out.confidence >= threshold) {
        const mode = mapOption(out.label);
        if (mode !== "paste" || !forced) return { mode, source: "jev", confidence: out.confidence };
      }
    } catch {
      /* 降级 */
    }
  }

  // ② OpenJev：Jev 线路兼容开源实现（外部服务；低置信自动交下一级）
  if (deps.openjev != null) {
    try {
      const out = await deps.openjev.decide(state, CLASSIFY_QUESTION, options);
      if (out !== null && out.confidence >= threshold) {
        const mode = mapOption(out.label);
        if (mode !== "paste" || !forced) return { mode, source: "openjev", confidence: out.confidence };
      }
    } catch {
      /* 降级 */
    }
  }

  // ③ LLM（deepseek-flash）：决策层不可用/低置信时
  if (deps.chat != null && deps.chat.apiKey.length > 0) {
    try {
      const mode = await llmClassify(forced, task, deps.chat, deps.fetchImpl ?? fetch);
      if (mode !== null && (mode !== "paste" || !forced)) return { mode, source: "llm" };
    } catch {
      /* 降级 */
    }
  }

  // ④ 正则兜底：确定性、离线可用
  // 传原文：classify 内部自行剥前缀并判定 forced（#80——剥过的文本会丢强制语境）
  return { mode: regexClassify(input.text, input.installedIds), source: "regex" };
}

/** 决策层标签 → 三分类模式（paste 判定优先，避免被 chat 子串误吞）。 */
function mapOption(label: string): TaskMode {
  const l = label.toLowerCase();
  if (l.includes(OPTION_PASTE)) return "paste";
  return l.includes(OPTION_AGENT) ? "agent" : "chat";
}

/** Jev 输入 state：任务 + 可用 agent 清单（路由判断需要知道谁在场）。 */
export function buildState(task: string, installedIds: string[]): string {
  return `可用执行代理: ${installedIds.length > 0 ? installedIds.join(", ") : "（无）"}\n用户请求: ${task}`;
}

/** 解析 LLM 分类输出（容错：整词、带前缀、"分类：AGENT" 等形态）。无法判定返回 null。 */
export function parseLlmMode(output: string | null | undefined): TaskMode | null {
  const t = (output ?? "").trim().toUpperCase();
  if (t.length === 0) return null;
  const hasPaste = /\bPASTE\b|粘贴|听写/.test(t);
  const hasAgent = /\bAGENT\b|执行|开发/.test(t);
  const hasChat = /\bCHAT\b|问答|聊天/.test(t);
  if (hasPaste && !hasAgent && !hasChat) return "paste";
  if (hasAgent && !hasChat && !hasPaste) return "agent";
  if (hasChat && !hasAgent && !hasPaste) return "chat";
  return null;
}

/** 提示词外置（#78）：resources/prompts/classify.md —— 改文件即生效，无需编译/重启。 */
const LLM_PROMPT_FALLBACK =
  "路由判定：AGENT=要改代码/文件（修复实现重构调试部署等）；CHAT=仅问答解释总结闲聊。只回一个词：AGENT 或 CHAT";

function llmPrompt(): string {
  return readPrompt("classify", LLM_PROMPT_FALLBACK);
}

/** LLM 分类超时（调参外置 #78：tuning.json classify.timeoutMs） */
const DEFAULT_LLM_TIMEOUT_MS = 3000;

/** 分类结果短 TTL 缓存（调参外置 #78：tuning.json classify.cacheTtlMs / cacheMax） */
const DEFAULT_CACHE_TTL_MS = 60_000;
const DEFAULT_CACHE_MAX = 128;
const classifyCache = new Map<string, { mode: TaskMode; at: number }>();

/** 缓存查询（纯函数式：过期即视为未命中并清理）。 */
export function cacheGet(key: string, now = Date.now()): TaskMode | null {
  const hit = classifyCache.get(key);
  if (hit === undefined) return null;
  if (now - hit.at > tuningNumber("classify", "cacheTtlMs", DEFAULT_CACHE_TTL_MS)) {
    classifyCache.delete(key);
    return null;
  }
  return hit.mode;
}

export function cachePut(key: string, mode: TaskMode, now = Date.now()): void {
  if (classifyCache.size >= tuningNumber("classify", "cacheMax", DEFAULT_CACHE_MAX)) {
    const oldest = [...classifyCache.entries()].sort((a, b) => a[1].at - b[1].at)[0];
    if (oldest !== undefined) classifyCache.delete(oldest[0]);
  }
  classifyCache.set(key, { mode, at: now });
}

/** 测试/诊断用：清空分类缓存。 */
export function cacheClear(): void {
  classifyCache.clear();
}

async function llmClassify(
  forced: boolean,
  task: string,
  chat: { provider: string; apiKey: string; model?: string; baseUrl?: string },
  fetchImpl: typeof fetch,
): Promise<TaskMode | null> {
  const cached = cacheGet(task);
  if (cached !== null) {
    recordLlmCall({ scene: "classify", provider: chat.provider, model: chat.model ?? "(cached)",
      params: { temperature: 0, top_p: 1, max_tokens: 0, reasoning_effort: "none" },
      promptChars: task.length, answerChars: cached.length, ms: 0, ok: true, note: "cache-hit" });
    return cached;
  }
  const providerId = chat.provider || DEFAULT_CHAT_PROVIDER;
  const provider = resolveProvider(providerId) ?? CHAT_PROVIDERS[DEFAULT_CHAT_PROVIDER]!;
  const baseUrl = (chat.baseUrl ?? provider.baseUrl).replace(/\/$/, "");
  const model = chat.model ?? provider.defaultModel;
  const params = profileFor("classify"); // 决策场景档：关思考 + temperature 0 + 小上限
  void forced; // 选项语义在 classify.md（数据层）：前缀强制时提示词已声明排除 PASTE
  const t0 = Date.now();
  // 超时保护：AbortSignal.timeout（Node 18+）；超时→抛错→上层降级到正则
  const resp = await fetchImpl(`${baseUrl}/chat/completions`, {
    signal: AbortSignal.timeout(tuningNumber("classify", "timeoutMs", DEFAULT_LLM_TIMEOUT_MS)),
    method: "POST",
    headers: { "Content-Type": "application/json", Authorization: `Bearer ${chat.apiKey}` },
    body: JSON.stringify({
      model,
      stream: false,
      ...params,
      messages: [
        { role: "system", content: llmPrompt() },
        { role: "user", content: task },
      ],
    }),
  });
  if (!resp.ok) {
    recordLlmCall({ scene: "classify", provider: providerId, model, params, promptChars: task.length,
      answerChars: 0, ms: Date.now() - t0, ok: false, error: `HTTP ${resp.status}` });
    return null;
  }
  const data = (await resp.json()) as {
    choices?: Array<{ message?: { content?: string } }>;
    usage?: { prompt_tokens?: number; completion_tokens?: number; total_tokens?: number };
  };
  const mode = parseLlmMode(data.choices?.[0]?.message?.content);
  recordLlmCall({ scene: "classify", provider: providerId, model, params, promptChars: task.length,
    answerChars: mode?.length ?? 0, ms: Date.now() - t0, ok: mode !== null, usage: data.usage });
  if (mode !== null) cachePut(task, mode); // 只缓存确定结果（解析失败不缓存，避免污染）
  return mode;
}
