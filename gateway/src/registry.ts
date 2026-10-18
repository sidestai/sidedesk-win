import { existsSync } from "node:fs";
import { join } from "node:path";
import type { SessionSpec } from "./sessions/types.ts";

/** 调用通道规格：kind = cli | acp | mcp；command/args 为启动形态（任务文本由适配器注入）。 */
export interface ChannelSpec {
  kind: "cli" | "acp" | "mcp";
  command: string;
  args: string;
  /**
   * session/request_permission 应答策略（#175）：缺省 reject。
   * allow = 自动挑选 allow_once 选项（绝不选 allow_always——不替用户写持久授权）；
   * 无匹配选项时一律回 cancelled，绝不让 agent 干等挂死整回合。
   */
  permission?: "allow" | "reject";
  /**
   * session/prompt 的 prompt 字段形态（#175）：缺省裸字符串（既有适配器实测可用）；
   * true = 标准 ContentBlock[]（[{type:"text",text}]）——DSH 走 schemastery 严格校验，裸字符串会被拒。
   */
  promptBlocks?: boolean;
}

/** 编码工具接入定义：aliases 供语音/文本点名（中英别名）；cliExes 兼作"已安装"探测锚点。 */
export interface AgentDef {
  id: string;
  displayName: string;
  aliases: string[];
  cliExes: string[];
  channels: ChannelSpec[];
  /**
   * 可选：PATH 之外的候选目录（#175，支持 %VAR% 环境变量展开）。
   * 解析顺序 = PATH 先、此处后。dsh 桌面版的安装器不保证把 dsh 加进 PATH，
   * 已知安装目录兜底；路径清单与 C# 侧模块探测判据互为镜像，改动两处同步。
   */
  resolveDirs?: string[];
  /**
   * 交互会话通道（#363）：声明即表示该引擎支持 /sessions 多轮会话。
   * 与 channels（一次性任务）并存、互不干扰；批 1 仅 claude。
   */
  session?: SessionSpec;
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
    // 交互会话：双向 stream-json（stdin 逐轮 user 帧）；权限档同一次性通道读 tuning agent.permissionMode
    // resumeArgs（#592）：claude 的 --resume <session_id> 是 CLI 既有开关，id 来自 session_init 事件
    session: { kind: "claude-stream-json", command: "claude", args: "-p --input-format stream-json --output-format stream-json --verbose", resumeArgs: "--resume {id}" },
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
  {
    // pi coding agent（#363 批 2）：RPC 模式 JSONL 双向会话；cliExes 含 pi/pi.cmd 双名（npm 垫片）
    id: "pi",
    displayName: "Pi",
    aliases: ["pi"],
    cliExes: ["pi", "pi.cmd"],
    channels: [{ kind: "cli", command: "pi", args: "--mode json" }],
    session: { kind: "pi-rpc", command: "pi", args: "--mode rpc --no-session" },
  },
  {
    // opencode（#363 批 2）：serve 模式 HTTP + SSE 会话；cliExes 含 opencode/opencode.cmd
    id: "opencode",
    displayName: "OpenCode",
    aliases: ["opencode", "open code"],
    cliExes: ["opencode", "opencode.cmd"],
    channels: [{ kind: "cli", command: "opencode", args: "run" }],
    session: { kind: "opencode-http", command: "opencode", args: "serve --hostname 127.0.0.1" },
  },
  {
    // DeepSeek DSH 桌面版（#175）：官方 agent harness 的 ACP v1 服务器（nightly 通道，
    // 协议演进中——升级 DSH 后先跑 test/acp.test.ts 再发版）。启动器是 Electron-as-node 的
    // dsh.cmd，无需外部 node；免鉴权（共享 ~/.dsh 匿名凭据），prompt 走标准 ContentBlock[]。
    // 别名不放裸 "dsh"：route() 是子串包含匹配，"dsh" 会命中英文 "handshake" 造成误路由。
    id: "dsh",
    displayName: "DeepSeek DSH",
    aliases: ["deepseek", "深度求索"],
    cliExes: ["dsh", "dsh.cmd"],
    resolveDirs: ["%LOCALAPPDATA%\\Programs\\DeepSeek Harness\\resources\\runtime\\cli\\bin"],
    // command 用 dsh.cmd：通道解析只探 ch.command 一个名字（cliExes 的其余名字仅用于 isInstalled），
    // Windows 侧真实文件名带扩展名——写 dsh 会在 resolveDirs 里探 bin\dsh 落空退回裸 spawn（ENOENT 实测）
    channels: [{ kind: "acp", command: "dsh.cmd", args: "--profile acp", permission: "allow", promptBlocks: true }],
    // 批 3：会话模式走前端权限确认（permission 字段只在 ChannelSpec，会话适配器上抛 permission_request 事件）
    session: { kind: "acp", command: "dsh.cmd", args: "--profile acp", promptBlocks: true },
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

/** 展开 %VAR% 环境变量引用；未定义的变量保留原样（可测纯函数）。 */
export function expandEnvVars(text: string): string {
  return text.replace(/%([^%]+)%/g, (whole, name: string) => process.env[name] ?? whole);
}

/**
 * 双路解析（#175）：先 PATH，再 agent.resolveDirs 候选目录（%VAR% 展开）。
 * 既有 agent 无 resolveDirs 时与 resolveOnPath 完全等价。
 */
export function resolveExe(exes: string[], dirs?: string[]): string | null {
  const onPath = resolveOnPath(exes);
  if (onPath !== null) return onPath;
  for (const raw of dirs ?? []) {
    const dir = expandEnvVars(raw);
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

/** agent 是否已安装：cliExes 经双路解析任一命中。 */
export function isInstalled(agent: AgentDef): boolean {
  return resolveExe(agent.cliExes, agent.resolveDirs) !== null;
}

/** 已安装 agent 列表（表序）。 */
export function installedAgents(): AgentDef[] {
  return AGENTS.filter(isInstalled);
}

export function findAgent(id: string): AgentDef | undefined {
  return AGENTS.find((a) => a.id === id);
}
