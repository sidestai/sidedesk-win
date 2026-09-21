import type { JevAdapter } from "./classifier.ts";

/**
 * NanoJev：内置的轻量决策层（#69）——Jev 范式（state + 问题 → 类型化选项 + 置信度）的
 * 本地零依赖实现，默认对所有用户可用；官方 JEV 仅在客户具备 Codex/OpenAI 时启用。
 *
 * 实现：特征打分（非生成式、零 token、微秒级）——
 *   动作词/文件对象/祈使句 → agent 侧加分；疑问词/解释类 → chat 侧加分；
 *   两侧得分接近（信号弱）→ 低置信，交由下一级（LLM）判定。
 * 置信度映射：0.5 + |分差|/8，钳制 [0, 0.95]；两侧皆无信号 → 0.3（必定降级）。
 */

/** 动作/开发信号（agent 路径）。 */
const AGENT_PATTERNS: Array<[RegExp, number]> = [
  [/(修复|修一下|实现|重构|开发|编写|改造|迁移|升级|调试|部署|执行|运行|跑一下|跑个|写个|写一个|改一下|改成|加上|删掉|移除|排查|定位|提交|合并)/, 3],
  [/(bug|fix|implement|refactor|debug|deploy|migrate|build|commit|merge|patch)/i, 3],
  [/(代码|文件|模块|函数|接口|仓库|分支|测试|脚本|配置|依赖|报错|日志|编译)/, 1.5],
  [/(\.ts|\.cs|\.js|\.py|\.json|\.md)\b/, 1.5],
];

/** 问答/解释信号（chat 路径）。 */
const CHAT_PATTERNS: Array<[RegExp, number]> = [
  [/(什么是|是什么|为什么|如何|怎么|怎样|解释|说明|总结|介绍|讲讲|聊聊|区别|原理|概念)/, 3],
  [/(\?|？)$/, 2],
  [/(what|why|how|explain|summar|describe|difference)/i, 3],
];

export interface NanoJevOptions {
  /** 触发降级的置信度上限（低于它由下一级接手）；默认 0.6 与链上阈值一致 */
  confidenceFloor?: number;
}

/** 对文本打分：(agent 分, chat 分)。 */
export function scoreSignals(text: string): { agent: number; chat: number } {
  let agent = 0;
  let chat = 0;
  for (const [re, w] of AGENT_PATTERNS) if (re.test(text)) agent += w;
  for (const [re, w] of CHAT_PATTERNS) if (re.test(text)) chat += w;
  return { agent, chat };
}

/** 从 buildState 的 state 串中取回用户请求（state 格式由本仓固定：末行 "用户请求: xxx"）。 */
export function extractRequest(state: string): string {
  const idx = state.lastIndexOf("用户请求:");
  return idx >= 0 ? state.slice(idx + "用户请求:".length).trim() : state.trim();
}

export function createNanoJev(opts: NanoJevOptions = {}): JevAdapter {
  const floor = opts.confidenceFloor ?? 0.6;
  return {
    async decide(state, _question, options) {
      const text = extractRequest(state);
      if (text.length === 0) return null;
      const { agent, chat } = scoreSignals(text);
      const diff = Math.abs(agent - chat);
      if (diff === 0) return { label: "chat", confidence: 0.3 }; // 双侧无信号/等分：必定降级
      const label = agent > chat ? "agent" : "chat";
      const confidence = Math.min(0.95, 0.5 + diff / 8);
      // 低于 floor 的置信度照常返回——链上据此降级（保留可观测性）
      void floor;
      void options;
      return { label, confidence };
    },
  };
}
