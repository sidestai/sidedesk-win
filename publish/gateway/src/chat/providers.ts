/**
 * Chat 路径的提供商表（#69）：内部拼接上下文后直连 LLM API（OpenAI 兼容 /chat/completions）。
 * 模型知识（baseUrl/默认模型）集中在服务层，宿主只传 provider + apiKey。
 * deepseek 默认模型 deepseek-flash（V4.1-Flash，2026-09 现行规范 ID；deepseek-chat 已退役）。
 */
export interface ChatProvider {
  baseUrl: string; // OpenAI 兼容基址（不含 /chat/completions）
  defaultModel: string;
}

export const CHAT_PROVIDERS: Record<string, ChatProvider> = {
  deepseek: { baseUrl: "https://api.deepseek.com", defaultModel: "deepseek-flash" },
  openai: { baseUrl: "https://api.openai.com/v1", defaultModel: "gpt-4o-mini" },
  qwen: { baseUrl: "https://dashscope.aliyuncs.com/compatible-mode/v1", defaultModel: "qwen-plus" },
  glm: { baseUrl: "https://open.bigmodel.cn/api/paas/v4", defaultModel: "glm-4" },
  kimi: { baseUrl: "https://api.moonshot.cn/v1", defaultModel: "moonshot-v1-8k" },
  doubao: { baseUrl: "https://ark.cn-beijing.volces.com/api/v3", defaultModel: "doubao-1-5-pro-32k-250115" },
  groq: { baseUrl: "https://api.groq.com/openai/v1", defaultModel: "llama-3.3-70b-versatile" },
  xai: { baseUrl: "https://api.x.ai/v1", defaultModel: "grok-3" },
  mistral: { baseUrl: "https://api.mistral.ai/v1", defaultModel: "mistral-large-latest" },
  // 批 2 补齐（ADR-0013）：宿主 AIConfig.SupportedModels 的内置项必须全部可被 chat 路由，
  // 否则出现"语音面板选得到、网关报 unknown chat provider"的必失败路径（实测：选文心一言即触发）。
  // baseUrl/默认模型与 AIConfig 对齐；anthropic 走其 OpenAI 兼容端点（原生 /v1/messages 不兼容本路径）。
  wenxin: { baseUrl: "https://qianfan.baidubce.com/v2", defaultModel: "ernie-4.0-8k" },
  hunyuan: { baseUrl: "https://api.hunyuan.cloud.tencent.com/v1", defaultModel: "hunyuan-large" },
  spark: { baseUrl: "https://spark-api-open.xf-yun.com/v1", defaultModel: "general" },
  minimax: { baseUrl: "https://api.minimax.chat/v1", defaultModel: "MiniMax-Text-01" },
  mimo: { baseUrl: "https://api.xiaomimimo.com/v1", defaultModel: "mimo-chat" },
  tencentcloud: { baseUrl: "https://api.lkeap.cloud.tencent.com/v1", defaultModel: "hunyuan-large" },
  anthropic: { baseUrl: "https://api.anthropic.com/v1", defaultModel: "claude-sonnet-4-20250514" },
  google: { baseUrl: "https://generativelanguage.googleapis.com/v1beta/openai", defaultModel: "gemini-2.0-flash" },
  cohere: { baseUrl: "https://api.cohere.ai/compatibility/v1", defaultModel: "command-r-plus" },
  together: { baseUrl: "https://api.together.xyz/v1", defaultModel: "meta-llama/Llama-3.3-70B-Instruct-Turbo" },
  perplexity: { baseUrl: "https://api.perplexity.ai", defaultModel: "sonar" },
};

/** 默认 chat 提供商（未指定时）。 */
export const DEFAULT_CHAT_PROVIDER = "deepseek";

export function resolveProvider(id: string): ChatProvider | null {
  return CHAT_PROVIDERS[id] ?? null;
}
