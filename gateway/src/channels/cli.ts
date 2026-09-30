import { spawn } from "node:child_process";
import type { SpawnOptions } from "node:child_process";
import type { ChannelSpec } from "../registry.ts";
import { tuningString } from "../config/resources.ts";

/** 事件 kind 的运行时清单——宿主 C# 侧的名单由此生成（gateway/tools/gen-contract.ts，ADR-0013），单一事实源在本文件。 */
export const AGENT_EVENT_KINDS = ["started", "thinking", "tool", "done", "failed", "cancelled"] as const;

/** SSE 事件帧前缀：server.ts 的 sseJob 与宿主 C# 的行解析共用（生成进 GatewayContract）。 */
export const SSE_DATA_PREFIX = "data: ";

/** 通道统一事件：与宿主 C# 侧通知映射一一对应。 */
export interface AgentEvent {
  kind: (typeof AGENT_EVENT_KINDS)[number];
  arg?: string;
  seconds?: number;
  turns?: number;
}

export interface ChannelRunResult {
  ok: boolean;
  result: string;
  seconds: number;
}

/** claude -p --output-format stream-json 的行事件解析（纯函数，fixture 见 test/cli.test.ts）。 */
export function parseClaudeStreamLine(line: string): AgentEvent | null {
  const t = (line ?? "").trim();
  if (t.length === 0) return null;
  let root: Record<string, unknown>;
  try {
    const parsed: unknown = JSON.parse(t);
    if (typeof parsed !== "object" || parsed === null) return null;
    root = parsed as Record<string, unknown>;
  } catch {
    return null;
  }
  const type = root["type"];
  if (type === "system") {
    return root["subtype"] === "init" ? { kind: "started" } : null;
  }
  if (type === "assistant") {
    const message = root["message"] as Record<string, unknown> | undefined;
    const content = message?.["content"];
    if (!Array.isArray(content)) return null;
    let toolName: string | undefined;
    let textPiece: string | undefined;
    for (const part of content) {
      if (typeof part !== "object" || part === null) continue;
      const p = part as Record<string, unknown>;
      if (p["type"] === "tool_use" && toolName === undefined) toolName = String(p["name"] ?? "tool");
      else if (p["type"] === "text" && textPiece === undefined && typeof p["text"] === "string")
        textPiece = truncate(p["text"]);
    }
    if (toolName !== undefined) return { kind: "tool", arg: toolName };
    if (textPiece !== undefined) return { kind: "thinking", arg: textPiece };
    return null;
  }
  if (type === "result") {
    const ok = root["subtype"] !== "error_during_execution";
    const durationMs = typeof root["duration_ms"] === "number" ? (root["duration_ms"] as number) : undefined;
    return {
      kind: ok ? "done" : "failed",
      arg: truncate(typeof root["result"] === "string" ? root["result"] : undefined),
      seconds: durationMs === undefined ? undefined : Math.round(durationMs / 100) / 10,
      turns: typeof root["num_turns"] === "number" ? (root["num_turns"] as number) : 0,
    };
  }
  return null;
}

function truncate(s: string | undefined, max = 80): string | undefined {
  if (s === undefined) return s;
  const t = s.replace(/[\r\n]+/g, " ").trim();
  return t.length <= max ? t : t.slice(0, max) + "…";
}

/** Windows 下杀整进程树（.cmd 垫片会派生子进程）。 */
export function killTree(pid: number | undefined): void {
  if (pid === undefined) return;
  // 非 Windows（本机 WSL 跑 node --test 时）：taskkill 不存在且 spawn 失败会异步爆
  // uncaughtException 污染测试进程，直接 SIGTERM（无需树杀——测试夹具都是单进程）
  if (process.platform !== "win32") {
    try { process.kill(pid, "SIGTERM"); } catch { /* 已退出 */ }
    return;
  }
  try {
    spawn("taskkill", ["/pid", String(pid), "/T", "/F"], { stdio: "ignore" });
  } catch {
    /* 已退出 */
  }
}

/**
 * CLI 通道：claude（stream-json，任务经 stdin）与其余工具（v1 纯文本捕获，任务作末参）。
 */
export async function runCli(
  spec: CommandSpec,
  task: string,
  onEvent: (ev: AgentEvent) => void,
  signal?: AbortSignal,
  env?: Record<string, string>,
): Promise<ChannelRunResult> {
  const isClaude = spec.args.includes("--output-format stream-json");
  // 任务注入：claude 走 stdin（规避转义/长度），其余工具作末参（spawn 数组传参无引号问题）
  // 权限档（#77）：headless 无人批准——默认 acceptEdits 让写入类任务真正落地；档位经 tuning.json agent.permissionMode 热调
  const argList = isClaude
    ? [...splitArgs(spec.args), ...claudePermissionArgs(tuningString("agent", "permissionMode", "acceptEdits"))]
    : [...splitArgs(spec.args), task];
  // .cmd 垫片须过 cmd /c；原生 exe 直启
  const useCmd = spec.command.toLowerCase().endsWith(".cmd") || spec.command === "claude";
  const child = useCmd
    ? spawn("cmd.exe", ["/c", spec.command, ...argList], cliSpawnOpts(env))
    : spawn(spec.command, argList, cliSpawnOpts(env));
  const started = Date.now();
  // claude 的 stream-json 自带 system/init 事件 → started；通用工具无事件流，由这里补发（避免双发）
  if (!isClaude) onEvent({ kind: "started" });

  return await new Promise<ChannelRunResult>((resolve) => {
    const output: string[] = [];
    let finalText = "";
    let ok = false;
    const finish = (r: ChannelRunResult) => {
      cleanup();
      resolve(r);
    };
    const onAbort = () => {
      killTree(child.pid);
      onEvent({ kind: "cancelled", seconds: elapsed(started) });
      finish({ ok: false, result: "", seconds: elapsed(started) });
    };
    const cleanup = () => {
      signal?.removeEventListener("abort", onAbort);
      child.stdout?.destroy();
      child.stderr?.destroy();
    };
    signal?.addEventListener("abort", onAbort);

    child.stdout!.setEncoding("utf8");
    child.stdout!.on("data", (chunk: string) => {
      for (const line of chunk.split(/\r?\n/)) {
        if (isClaude) {
          const ev = parseClaudeStreamLine(line);
          if (!ev) continue;
          if (ev.kind === "done" || ev.kind === "failed") {
            ok = ev.kind === "done";
            finalText = ev.arg ?? "";
          }
          onEvent(ev);
        } else if (line.trim().length > 0) {
          output.push(line);
        }
      }
    });
    child.stderr!.setEncoding("utf8");
    child.stderr!.on("data", () => { /* 噪声忽略；失败由退出码判定 */ });
    child.on("close", (code) => {
      if (isClaude) {
        if (finalText === "" && !ok) onEvent({ kind: "failed", seconds: elapsed(started) });
        finish({ ok, result: finalText, seconds: elapsed(started) });
      } else {
        const text = output.join("\n").trim();
        const done = code === 0 && text.length > 0;
        onEvent(done ? { kind: "done", arg: truncate(text), seconds: elapsed(started) } : { kind: "failed", seconds: elapsed(started) });
        finish({ ok: done, result: text, seconds: elapsed(started) });
      }
    });
    child.on("error", (err) => {
      onEvent({ kind: "failed", arg: err.message });
      finish({ ok: false, result: "", seconds: elapsed(started) });
    });

    if (isClaude) {
      child.stdin!.write(task + "\n");
      child.stdin!.end();
    } else {
      child.stdin!.end();
    }
  });
}

export interface CommandSpec {
  command: string;
  args: string;
}

/** claude 支持的权限档（#77）：default=逐次批准（headless 下写入必被拒）；acceptEdits=编辑/写入免交互；plan=只读。 */
const CLAUDE_PERMISSION_MODES = new Set(["default", "acceptEdits", "plan", "bypassPermissions"]);

/** 权限档 → 命令行参数（纯函数）：非法档返回空（用 claude 默认），bypassPermissions 仅经 tuning.json 显式开启。 */
export function claudePermissionArgs(mode: string): string[] {
  const m = mode.trim();
  if (m.length === 0 || m === "default" || !CLAUDE_PERMISSION_MODES.has(m)) return [];
  return [`--permission-mode=${m}`];
}

function cliSpawnOpts(env?: Record<string, string>): SpawnOptions {
  // 任务级临时注入（#67）：合并当前环境，宿主传来的 API Key 等仅存在于子进程环境
  return { stdio: ["pipe", "pipe", "pipe"], windowsHide: true, env: { ...process.env, ...env } };
}

function splitArgs(args: string): string[] {
  return args.trim().length === 0 ? [] : args.split(" ").filter((a) => a.length > 0);
}

function elapsed(startMs: number): number {
  return Math.round((Date.now() - startMs) / 100) / 10;
}
