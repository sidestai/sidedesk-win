import { combine, type ContextSource } from "./registry.ts";
import { readPrompt } from "../config/resources.ts";

/**
 * 上下文装配器（#69）：按固定顺序分层拼装派发给 agent 的完整提示词。
 * 固定七段（键与顺序见 registry.SECTION_ORDER）——各段 renderer 纯函数，段间统一分隔。
 * 融合两套参考实现：
 * - opencode V2：来源合并而非覆盖、顺序即契约、渲染确定性（同输入同输出）
 * - dsh：装配瀑布（extraSources 作干预点，对应 system-prompt/assemble；插件可追加段/覆写段）、
 *   技能目录层（skill/catalog：只列名与一句话，正文按需读取）、渐进披露（见 registry 注释）
 */

export interface AssembleInput {
  /** 用户任务（必填，永远最后一段） */
  task: string;
  /** 记忆召回内容（宿主供料；为空则整段跳过） */
  memory?: string;
  /** 工程物料摘要（宿主供料；v1 预留） */
  materials?: string;
  /** 技能目录：名称 + 一句话（正文按需读取，不前置塞入） */
  skillCatalog?: string;
  /** 运行环境信息（缺省由当前进程推断） */
  environment?: { os?: string; cwd?: string; now?: string };
  /** 可用通道/工具描述（由 dispatch 侧按注册表生成） */
  tools?: string;
}

/**
 * 装配选项：瀑布式扩展点（dsh system-prompt/assemble 干预的轻量对应）。
 * extraSources 可追加新段或**覆写**同名段（后写胜出，实现"插件干预装配"语义）。
 */
export interface AssembleOptions {
  extraSources?: ContextSource[];
}

/** 段间分隔符（统一，渲染可断言）。 */
export const SECTION_SEPARATOR = "\n\n---\n\n";

/** 段标题（英文稳定，不受宿主语言影响——提示词面向模型，不是用户可见文案）。 */
const SECTION_TITLES: Record<string, string> = {
  "core/base": "## Role",
  "core/environment": "## Environment",
  "core/tools": "## Available Tools",
  "skill/catalog": "## Available Skills",
  "memory/recall": "## Relevant Memory",
  "project/materials": "## Project Materials",
  "task/user": "## Task",
};

/** 基础角色段兜底（外置提示词见 resources/prompts/chat-base.md；#78 数据/程序分离）。 */
const BASE_PROMPT_FALLBACK =
  "You are SideDesk desktop assistant. Answer from the provided context; keep it concise; " +
  "if the context lacks the answer, say so instead of guessing.";

/** 渲染单段：`## Title\n内容`（阈值内的确定性格式）。 */
export function renderSection(key: string, content: string): string {
  const title = SECTION_TITLES[key] ?? `## ${key}`;
  return `${title}\n${content.trim()}`;
}

/** 装配结果：完整提示词 + 实际入段的键清单（按渲染序，供调试观测）。 */
export interface AssembledContext {
  prompt: string;
  sections: string[];
}

/**
 * 装配完整提示词：内置七段 → 合并 extraSources（瀑布干预）→ 校验/排序/截断 → 渲染 → 连接。
 * extraSources 中与内置段同键者覆写内置段（后写胜出）。
 */
export function assembleContext(input: AssembleInput, options?: AssembleOptions): AssembledContext {
  const env = input.environment ?? {};
  const envParts = [
    `OS: ${env.os ?? process.platform}`,
    `CWD: ${env.cwd ?? process.cwd()}`,
    `Time: ${env.now ?? new Date().toISOString()}`,
  ];

  const builtin: ContextSource[] = [
    { key: "core/base", content: readPrompt("chat-base", BASE_PROMPT_FALLBACK) },
    { key: "core/environment", content: envParts.join("\n") },
    { key: "core/tools", content: input.tools ?? "" },
    { key: "skill/catalog", content: input.skillCatalog ?? "" },
    { key: "memory/recall", content: input.memory ?? "" },
    { key: "project/materials", content: input.materials ?? "" },
    { key: "task/user", content: input.task },
  ];

  // 瀑布合并：同名键后写胜出（插件可替换任意内置段，对应 dsh assemble 干预点）
  const overridden = new Map<string, ContextSource>();
  for (const s of builtin) overridden.set(s.key, s);
  for (const s of options?.extraSources ?? []) overridden.set(s.key, s);

  const combined = combine([...overridden.values()]);
  return {
    prompt: combined.map((s) => renderSection(s.key, s.content)).join(SECTION_SEPARATOR),
    sections: combined.map((s) => s.key),
  };
}
