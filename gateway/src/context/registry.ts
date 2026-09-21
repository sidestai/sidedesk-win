import { readTuning } from "../config/resources.ts";

/**
 * 上下文来源注册表（#69）：融合两套参考实现——
 * - opencode V2 System Context Registry：稳定命名空间键 + 确定性键序 + 重复键报错
 * - dsh（DeepSeek Harness）：上下文公式（系统提示 + 技能目录 + 历史 + 工具结果）分层注入、
 *   system-prompt/assemble 瀑布式装配点、渐进披露（工具目录首轮最小集后晋升）、
 *   固定阅读预算（dsh-memory-pyramid：recall 成本不随记忆量增长）
 * 契约：键必须在 SECTION_ORDER 内；重复键报错；渲染按声明顺序（确定性）。
 */

/** 段键固定顺序（数组序即契约；对齐 dsh 的 assemble 阶段分层与 opencode 的 contribution-key 稳定序）。 */
export const SECTION_ORDER = [
  "core/base", // 角色与总约束（dsh：persona/唯一系统提示）
  "core/environment", // 运行环境（OS/cwd/时间）（dsh：环境上下文）
  "core/tools", // 可用通道与工具（dsh：工具 schema 每步携带；渐进披露见下）
  "skill/catalog", // 技能目录：只列名+一句话，正文按需读取（dsh 独有层：skill-catalog）
  "memory/recall", // 记忆召回（宿主供料，来自 MemoryStoreService；固定阅读预算）
  "project/materials", // 工程物料摘要（宿主供料，v1 预留）
  "task/user", // 用户任务（永远最后）
] as const;

/**
 * 渐进披露（dsh bootstrap 思路，P2 接运行时状态）：
 * 首轮只暴露最小工具集（如 read/bash），出现首个 durable tool/call 后晋升为完整目录；
 * v1 以 core/tools 段的小预算（500 字符）近似该效果——全量工具描述不前置塞入。
 */

export type SectionKey = (typeof SECTION_ORDER)[number];

export interface ContextSource {
  /** 稳定命名空间键（域/名） */
  key: SectionKey;
  /** 已渲染内容（空字符串视为缺省，装配时跳过） */
  content: string;
  /** 段字符预算（超出头尾保留截断；未指定用 budgetFor：tuning.json → FALLBACK_BUDGETS） */
  budget?: number;
}

/**
 * 各段预算兜底值（颗粒度控制）。
 * 固定预算语义对齐 dsh-memory-pyramid：固定阅读预算下 recall 成本不随记忆量增长。
 * 调参外置（#78）：实际值读 resources/tuning.json 的 context.budgets。
 */
export const FALLBACK_BUDGETS: Record<SectionKey, number> = {
  "core/base": 600,
  "core/environment": 300,
  "core/tools": 300, // 渐进披露：小预算即"首轮最小集"的近似
  "skill/catalog": 600,
  "memory/recall": 1500, // 收紧：固定阅读预算下 recall 成本不随记忆量增长（dsh-memory-pyramid）
  "project/materials": 2500,
  "task/user": 1500,
};

/** 取某段预算：优先 tuning.json context.budgets，缺失回退 FALLBACK_BUDGETS。 */
export function budgetFor(key: SectionKey): number {
  const tuning = readTuning().context;
  if (typeof tuning === "object" && tuning !== null) {
    const budgets = (tuning as { budgets?: Record<string, unknown> }).budgets;
    const v = budgets?.[key];
    if (typeof v === "number" && Number.isFinite(v)) return v;
  }
  return FALLBACK_BUDGETS[key];
}

/** 截断标记（头尾保留时中间插入）。 */
export const TRUNCATION_MARK = "\n…[truncated]…\n";

/**
 * 头尾保留截断：超预算时保留头部 2/3 与尾部 1/3（工具输出/日志类内容头尾信息密度最高）。
 * budget ≤ 0 或未超限原样返回。
 */
export function truncateHeadTail(text: string, budget: number): string {
  if (budget <= 0 || text.length <= budget) return text;
  const available = budget - TRUNCATION_MARK.length;
  if (available <= 0) return text.slice(0, Math.max(0, budget));
  const head = Math.floor(available * (2 / 3));
  const tail = available - head;
  return text.slice(0, head) + TRUNCATION_MARK + text.slice(text.length - tail);
}

/** 排序 + 校验（纯函数）：按 SECTION_ORDER 排序；键不合法或重复抛错。 */
export function normalize(sources: ContextSource[]): ContextSource[] {
  const seen = new Set<string>();
  for (const s of sources) {
    if (!SECTION_ORDER.includes(s.key)) throw new Error(`unknown context section key: ${s.key}`);
    if (seen.has(s.key)) throw new Error(`duplicate context section key: ${s.key}`);
    seen.add(s.key);
  }
  return [...sources].sort(
    (a, b) => SECTION_ORDER.indexOf(a.key) - SECTION_ORDER.indexOf(b.key),
  );
}

/** 合并：校验 + 排序 + 逐段截断（空内容段剔除）。 */
export function combine(sources: ContextSource[]): ContextSource[] {
  return normalize(sources)
    .filter((s) => s.content.trim().length > 0)
    .map((s) => ({ ...s, content: truncateHeadTail(s.content, s.budget ?? budgetFor(s.key)) }));
}
