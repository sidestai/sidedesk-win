import { AGENTS, findAgent } from "./registry.ts";
import { tuningStrings, tuningString } from "./config/resources.ts";

/** 路由决策：目标 agent + 首选通道 + 剥离前缀后的任务文本。 */
export interface RouteDecision {
  agentId: string;
  channelKind: "cli" | "acp" | "mcp";
  taskText: string;
}

/** 语音任务前缀兜底（外置 #78：tuning.json router.taskPrefixes）。 */
export const FALLBACK_TASK_PREFIXES = ["任务 ", "任务:", "任务："];

/** 当前生效前缀（读数据层：改文件即生效，无需编译/重启）。 */
export function taskPrefixes(): string[] {
  return tuningStrings("router", "taskPrefixes", FALLBACK_TASK_PREFIXES);
}

export function looksLikeTask(text: string | null | undefined): boolean {
  const t = (text ?? "").trimStart();
  return taskPrefixes().some((p) => t.toLowerCase().startsWith(p.toLowerCase()));
}

export function stripPrefix(text: string | null | undefined): string {
  const t = (text ?? "").trimStart();
  for (const p of taskPrefixes()) {
    if (t.toLowerCase().startsWith(p.toLowerCase())) return t.slice(p.length).trim();
  }
  return t;
}

/**
 * 任务路由（纯函数）：
 * ① 文本点名（aliases 包含匹配，最长别名命中优先防误报）且已安装 → 用之；
 * ② 未点名 → preferred（需已安装）；③ 再退到任意已安装；④ 无可用 → null。
 */
export function route(
  text: string | null | undefined,
  installedIds: string[],
  preferred = "claude",
): RouteDecision | null {
  const task = stripPrefix(text);
  if (task.length === 0 || installedIds.length === 0) return null;

  let named: AgentId | null = null;
  let namedLen = 0;
  for (const agent of AGENTS) {
    if (!installedIds.includes(agent.id)) continue;
    for (const alias of agent.aliases) {
      if (alias.length > namedLen && task.toLowerCase().includes(alias.toLowerCase())) {
        named = agent.id;
        namedLen = alias.length;
      }
    }
  }
  const target =
    named ??
    (installedIds.includes(preferred) ? preferred : null) ??
    AGENTS.find((a) => installedIds.includes(a.id))?.id ??
    null;
  if (target === null) return null;
  const def = findAgent(target);
  if (!def) return null;
  return { agentId: def.id, channelKind: def.channels[0]!.kind, taskText: task };
}

type AgentId = string;

/**
 * 任务分类（#69 架构）：chat 类 → 内部拼上下文调 LLM API；执行/开发类 → claude CLI（自带记忆）。
 * 规则（按优先级）：
 * ① 点名了已安装 agent（claude/codex/qoder…）→ agent；
 * ② 命中动作词（修复/实现/重构/开发/写/改/调试/部署/执行/跑/build/fix/implement/refactor…）→ agent；
 * ③ 其余（问句/解释/总结/闲聊）→ chat。
 */
export type TaskMode = "chat" | "agent" | "paste";

/** 动作词表兜底（外置 #78：tuning.json router.actionPattern）。 */
const FALLBACK_ACTION_PATTERN =
  "修复|修一下|实现|重构|开发|编写|创建|新建|生成|改造|迁移|升级|调试|部署|执行|运行|跑一下|跑个|写个|写一个|改一下|改成|加上|删掉|移除|排查|定位|build|fix|implement|refactor|debug|deploy|migrate|test";

/** 用数据层模式串构造正则（非法正则回退兜底串）。 */
function actionPattern(): RegExp {
  const raw = tuningString("router", "actionPattern", FALLBACK_ACTION_PATTERN);
  try {
    return new RegExp("(" + raw + ")", "i");
  } catch {
    return new RegExp("(" + FALLBACK_ACTION_PATTERN + ")", "i");
  }
}

export function classify(text: string | null | undefined, installedIds: string[]): TaskMode {
  // #80 三分类：PASTE=普通听写（无前缀且无动作信号，LLM 层可纠正问句为 CHAT）
  const forced = looksLikeTask(text);
  const t = stripPrefix(text);
  if (t.length === 0) return "paste";
  for (const agent of AGENTS) {
    if (!installedIds.includes(agent.id)) continue;
    for (const alias of agent.aliases) {
      if (t.toLowerCase().includes(alias.toLowerCase())) return "agent";
    }
  }
  if (actionPattern().test(t)) return "agent";
  return forced ? "chat" : "paste"; // 前缀=强制路由口令：绝不 PASTE
}
