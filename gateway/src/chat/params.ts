/**
 * LLM 调用参数档（#69）：按场景固化的参数画像——唯一事实源，chat / classify 共用。
 * 设计依据（2026-09 实测）：
 * - **统一关思考**（reasoning_effort: "none"）：决策与问答都属"低推理需求"场景；
 *   实测开启时 flash 的 reasoning 会吃满 token 预算导致 content 为空（finish_reason=length），
 *   且成本/延迟显著上升（分类实测从 300–800ms 降到同量级但零推理 token）。
 * - **classify**：temperature 0（判定需确定性）；max_tokens 32（单 token 答案的余量）。
 * - **chat**：temperature 0.6（自然表达）；max_tokens 800（足够一段回答又不易跑飞）；
 *   top_p 0.95（DeepSeek 官方推荐搭配 temperature 的通用值）。
 */

export interface LlmCallParams {
  temperature: number;
  top_p: number;
  max_tokens: number;
  reasoning_effort: "none" | "low" | "medium" | "high";
}

export type LlmScene = "classify" | "chat";

export const SCENE_PROFILES: Record<LlmScene, LlmCallParams> = {
  classify: { temperature: 0, top_p: 1, max_tokens: 32, reasoning_effort: "none" },
  chat: { temperature: 0.6, top_p: 0.95, max_tokens: 800, reasoning_effort: "none" },
};

/** 取场景参数档（可被调用方按字段覆盖）。 */
export function profileFor(scene: LlmScene, overrides?: Partial<LlmCallParams>): LlmCallParams {
  return { ...SCENE_PROFILES[scene], ...overrides };
}
