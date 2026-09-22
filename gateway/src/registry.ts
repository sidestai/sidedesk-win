import { existsSync } from "node:fs";
import { join } from "node:path";

/** 调用通道规格：kind = cli | acp | mcp；command/args 为启动形态（任务文本由适配器注入）。 */
export interface ChannelSpec {
  kind: "cli" | "acp" | "mcp";
  command: string;
  args: string;
}

/** 编码工具接入定义：aliases 供语音/文本点名（中英别名）；cliExes 兼作"已安装"探测锚点。 */
export interface AgentDef {
  id: string;
  displayName: string;
  aliases: string[];
  cliExes: string[];
  channels: ChannelSpec[];
}

/**
 * Agent 通道注册表（#65 固化，本文件为唯一事实源）。
 * 通道能力矩阵（2026-09 调研，issue #65）：
 * - claude：仅 CLI（用户指定只接 Claude Code CLI，不接 claude app / ACP 适配器 / MCP serve）
 * - gemini 原生 ACP；codex 走 @zed-industries/codex-acp；qoder/trae 原生 ACP（qodercli/traecli）
 * - MCP 为通用预留通道，当前无绑定 agent
 * channels 数组顺序即优先级（ACP > CLI），dispatcher 逐级回退。
 */
export const AGENTS: AgentDef[] = [
  {
    id: "claude",
    displayName: "Claude Code",
    aliases: ["claude", "claude code", "克劳德"],
    cliExes: ["claude", "claude.cmd"],
    channels: [{ kind: "cli", command: "claude", args: "-p --output-format stream-json --verbose" }],
  },
  {
    id: "codex",
    displayName: "Codex CLI",
    aliases: ["codex"],
    cliExes: ["codex", "codex.cmd"],
    channels: [
      { kind: "acp", command: "cmd.exe", args: "/c npx -y @zed-industries/codex-acp" },
      { kind: "cli", command: "codex", args: "exec --json -" },
    ],
  },
  {
    id: "gemini",
    displayName: "Gemini CLI",
    aliases: ["gemini"],
    cliExes: ["gemini", "gemini.cmd"],
    channels: [
      { kind: "acp", command: "gemini", args: "--experimental-acp" },
      { kind: "cli", command: "gemini", args: "-p" },
    ],
  },
  {
    id: "qoder",
    displayName: "Qoder",
    aliases: ["qoder"],
    cliExes: ["qoder", "qoder.cmd", "qodercli"],
    channels: [
      { kind: "acp", command: "qodercli", args: "--acp" },
      { kind: "cli", command: "qoder", args: "" },
    ],
  },
  {
    id: "trae",
    displayName: "Trae",
    aliases: ["trae"],
    cliExes: ["trae", "trae.cmd", "traecli"],
    channels: [
      { kind: "acp", command: "traecli", args: "acp serve" },
      { kind: "cli", command: "trae", args: "" },
    ],
  },
  {
    id: "doubao",
    displayName: "豆包",
    aliases: ["豆包", "doubao"],
    cliExes: ["doubao", "doubao.cmd"],
    channels: [{ kind: "cli", command: "doubao", args: "" }],
  },
  {
    id: "workbuddy",
    displayName: "WorkBuddy",
    aliases: ["workbuddy"],
    cliExes: ["workbuddy", "wbuddy"],
    channels: [{ kind: "cli", command: "workbuddy", args: "" }],
  },
];

/** 在 PATH 目录中解析可执行文件（Windows ';' 分隔；.cmd 垫片按文件名直接探测）。 */
export function resolveOnPath(exes: string[]): string | null {
  const path = process.env.PATH ?? "";
  const dirs = path.split(";").map((d) => d.trim()).filter((d) => d.length > 0);
  for (const dir of dirs) {
    for (const exe of exes) {
      const full = join(dir, exe);
      try {
        if (existsSync(full)) return full;
      } catch {
        /* 不可访问目录跳过 */
      }
    }
  }
  return null;
}

/** agent 是否已安装：cliExes 任一命中 PATH。 */
export function isInstalled(agent: AgentDef): boolean {
  return resolveOnPath(agent.cliExes) !== null;
}

/** 已安装 agent 列表（表序）。 */
export function installedAgents(): AgentDef[] {
  return AGENTS.filter(isInstalled);
}

export function findAgent(id: string): AgentDef | undefined {
  return AGENTS.find((a) => a.id === id);
}
