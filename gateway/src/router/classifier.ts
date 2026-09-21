import { classify as regexClassify, stripPrefix, type TaskMode } from "../router.ts";
import { CHAT_PROVIDERS, DEFAULT_CHAT_PROVIDER, resolveProvider } from "../chat/providers.ts";

/**
 * 任务分类三级链（#69）：**Jev → deepseek-flash → 正则**（用户指定优先级）。
 * - Jev（TypeSafe System One）：决策层模型，输入 state+问题 → 类型化选项 + 置信度；首选，最快最省。
 * - LLM 分类：deepseek-flash（chat 密钥已在手），产出单 token 判定；Jev 不可用时启用。
 * - 正则：确定性兜底（离线/无密钥时仍可用）。
 * 每级失败或低置信自动降级；返回 source 供观测。
 */

export interface ClassifyInput {
  text: string;
  installedIds: string[];
}

export interface ClassifyResult {
  mode: TaskMode;
  source: "jev" | "llm" | "regex";
  confidence?: number;
}

/** Jev 适配器接口：接入方式（官方 API / 本地守护进程 / MCP）由实现决定，此处只约定语义。 */
export interface JevAdapter {
  decide(state: string, question: string, options: string[]): Promise<{ label: string; confidence: number } | null>;
}

export interface ClassifyDeps {
  jev?: JevAdapter | null;
  /** chat 凭据（用于 LLM 分类；缺省时跳过该级） */
  chat?: { provider: string; apiKey: string; model?: string; baseUrl?: string } | null;
  /** 置信度阈值：低于此值视为不确定，降级到下一级（Jev 返回完整概率分布） */
  confidenceThreshold?: number;
  /** 测试注入：覆盖 fetch */
  fetchImpl?: typeof fetch;
}

const CLASSIFY_QUESTION = "这段请求应该由谁来处理？";
const OPTION_CHAT = "chat";
const OPTION_AGENT = "agent";

/**
 * 三级分类：逐级尝试，任一给出确定结果即返回；全部失效落到正则。
 */
export async function classifyTask(input: ClassifyInput, deps: ClassifyDeps = {}): Promise<ClassifyResult> {
  const task = stripPrefix(input.text);
  if (task.length === 0) return { mode: "chat", source: "regex" };
  const threshold = deps.confidenceThreshold ?? 0.6;

  // ① Jev：决策层首选
  if (deps.jev != null) {
    try {
      const state = buildState(task, input.installedIds);
      const out = await deps.jev.decide(state, CLASSIFY_QUESTION, [OPTION_CHAT, OPTION_AGENT]);
      if (out !== null && out.confidence >= threshold) {
        const mode = out.label.toLowerCase().includes(OPTION_AGENT) ? "agent" : "chat";
        return { mode, source: "jev", confidence: out.confidence };
      }
    } catch {
      /* 降级 */
    }
  }

  // ② LLM（deepseek-flash）：Jev 不可用/低置信时
  if (deps.chat != null && deps.chat.apiKey.length > 0) {
    try {
      const mode = await llmClassify(task, deps.chat, deps.fetchImpl ?? fetch);
      if (mode !== null) return { mode, source: "llm" };
    } catch {
      /* 降级 */
    }
  }

  // ③ 正则兜底：确定性、离线可用
  return { mode: regexClassify(task, input.installedIds), source: "regex" };
}

/** Jev 输入 state：任务 + 可用 agent 清单（路由判断需要知道谁在场）。 */
export function buildState(task: string, installedIds: string[]): string {
  return `可用执行代理: ${installedIds.length > 0 ? installedIds.join(", ") : "（无）"}\n用户请求: ${task}`;
}

/** 解析 LLM 分类输出（容错：整词、带前缀、"分类：AGENT" 等形态）。无法判定返回 null。 */
export function parseLlmMode(output: string | null | undefined): TaskMode | null {
  const t = (output ?? "").trim().toUpperCase();
  if (t.length === 0) return null;
  const hasAgent = /\bAGENT\b|执行|开发/.test(t);
  const hasChat = /\bCHAT\b|问答|聊天/.test(t);
  if (hasAgent && !hasChat) return "agent";
  if (hasChat && !hasAgent) return "chat";
  return null;
}

const LLM_PROMPT =
  "你是任务路由器。判断下面的用户请求应该走哪条路径，只回答一个词：\n" +
  "AGENT —— 需要执行/开发/修改代码或文件（修复、实现、重构、调试、部署、跑测试等）；\n" +
  "CHAT —— 只需要问答/解释/总结/闲聊，不需要动代码或文件。\n" +
  "只输出 AGENT 或 CHAT，不要任何其他文字。";

async function llmClassify(
  task: string,
  chat: { provider: string; apiKey: string; model?: string; baseUrl?: string },
  fetchImpl: typeof fetch,
): Promise<TaskMode | null> {
  const providerId = chat.provider || DEFAULT_CHAT_PROVIDER;
  const provider = resolveProvider(providerId) ?? CHAT_PROVIDERS[DEFAULT_CHAT_PROVIDER]!;
  const baseUrl = (chat.baseUrl ?? provider.baseUrl).replace(/\/$/, "");
  const model = chat.model ?? provider.defaultModel;
  const resp = await fetchImpl(`${baseUrl}/chat/completions`, {
    method: "POST",
    headers: { "Content-Type": "application/json", Authorization: `Bearer ${chat.apiKey}` },
    body: JSON.stringify({
      model,
      stream: false,
      // 分类是决策任务：关思考（实测 reasoning_effort:none 零推理 token、finish=stop 直接出词；
      // 开启时 32 token 预算会被 reasoning 占满导致 content 为空）
      reasoning_effort: "none",
      max_tokens: 32,
      temperature: 0,
      messages: [
        { role: "system", content: LLM_PROMPT },
        { role: "user", content: task },
      ],
    }),
  });
  if (!resp.ok) return null;
  const data = (await resp.json()) as { choices?: Array<{ message?: { content?: string } }> };
  return parseLlmMode(data.choices?.[0]?.message?.content);
}
