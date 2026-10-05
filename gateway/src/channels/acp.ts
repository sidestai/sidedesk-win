import { spawn } from "node:child_process";
import { buildNotification, buildRequest, buildResponse, parseLine } from "../jsonrpc.ts";
import type { ChannelSpec } from "../registry.ts";
import { killTree, type AgentEvent, type ChannelRunResult } from "./cli.ts";

/**
 * ACP 通道（Agent Client Protocol，newline-delimited JSON-RPC 2.0）：
 * initialize → initialized → session/new → session/prompt → 订阅 session/update 进度 → prompt 响应即完成。
 * 会话字段按 agentclientprotocol.com 常见形态防御式解析（agent_message_chunk / agent_thought_chunk / tool_call / plan）。
 *
 * #175 起对 server→client 请求显式应答：session/request_permission 按通道 permission 策略
 * 自动挑选选项（缺省 reject；allow 只挑 allow_once，绝不写持久授权），未知请求回 -32601。
 * 此前"v1 忽略"会导致会发权限请求的 agent（如 DeepSeek DSH）挂死整回合。
 */
export async function runAcp(
  ch: ChannelSpec,
  task: string,
  onEvent: (ev: AgentEvent) => void,
  signal?: AbortSignal,
  env?: Record<string, string>,
  resolvedExe?: string | null,
): Promise<ChannelRunResult> {
  // ACP 适配器多为 npx 形态（cmd /c npx -y pkg）——注册表 args 已含完整垫片参数
  const argList = ch.args.trim().length === 0 ? [] : ch.args.split(" ").filter((a) => a.length > 0);
  const sp = buildSpawn(ch.command, argList, resolvedExe);
  const child = spawn(sp.file, sp.argv, {
    stdio: ["pipe", "pipe", "pipe"],
    windowsHide: true,
    env: { ...process.env, ...env },
    windowsVerbatimArguments: sp.verbatim,
  });
  const started = Date.now();
  let nextId = 1;

  return await new Promise<ChannelRunResult>((resolve) => {
    let buffer = "";
    let sessionId: string | undefined;
    let finalText = "";
    const messageChunks: string[] = [];
    const pending = new Map<number, (result: unknown, error?: unknown) => void>();

    const finish = (ok: boolean, result: string) => {
      signal?.removeEventListener("abort", onAbort);
      try { child.stdin.end(); } catch { /* 已关 */ }
      killTree(child.pid);
      resolve({ ok, result, seconds: elapsed(started) });
    };
    const onAbort = () => {
      onEvent({ kind: "cancelled", seconds: elapsed(started) });
      finish(false, "");
    };
    signal?.addEventListener("abort", onAbort);

    const send = (line: string) => {
      try { child.stdin.write(line + "\n"); } catch { /* 会话已死 */ }
    };
    const request = (method: string, params?: unknown): Promise<unknown> =>
      new Promise((res) => {
        const id = nextId++;
        pending.set(id, (result, error) => res(error ?? result));
        send(buildRequest(id, method, params));
      });

    const start = async () => {
      onEvent({ kind: "started" });
      // JSON-RPC 错误响应必须显形（request 以 error ?? result 结算，错误对象静默流到下一步
      // 会变成更远的怪异失败——如 sessionId=undefined 才在 prompt 上报 -32602）
      const asError = (r: unknown): string | null => {
        const e = r as { code?: unknown; message?: unknown } | null;
        return e !== null && typeof e === "object" && typeof e.code === "number" && typeof e.message === "string"
          ? `${e.code}: ${e.message}`
          : null;
      };
      const initErr = asError(await request("initialize", {
        protocolVersion: 1,
        clientCapabilities: {},
        clientInfo: { name: "sidedesk-gateway", version: "0.1.0" },
      }));
      if (initErr !== null) throw new Error(`initialize error ${initErr}`);
      send(buildNotification("initialized"));
      // mcpServers 必带空数组：DSH 的 schemastery 严格校验拒绝缺键（探针实测）
      const newSession = (await request("session/new", { cwd: process.cwd(), mcpServers: [] })) as
        | { sessionId?: string }
        | undefined;
      const newSessionErr = asError(newSession);
      if (newSessionErr !== null) throw new Error(`session/new error ${newSessionErr}`);
      sessionId = newSession?.sessionId;
      // #175：prompt 形态随通道——DSH 走标准 ContentBlock[]（严格校验拒裸字符串），既有适配器按裸字符串
      const prompt = ch.promptBlocks === true ? [{ type: "text", text: task }] : task;
      // 不 await：prompt 的响应经下方行循环解析（进度通知先于响应到达）
      void request("session/prompt", { sessionId, prompt }).then((result) => {
        // JSON-RPC 错误响应必须显形为 failed——落成"空文本的成功"与 #160 终态记账同族假成功
        const err = result as { code?: unknown; message?: unknown } | undefined;
        if (err !== null && typeof err === "object" && typeof err.code === "number" && typeof err.message === "string") {
          onEvent({ kind: "failed", arg: `prompt error ${err.code}: ${err.message}`, seconds: elapsed(started) });
          finish(false, "");
          return;
        }
        const stop = result as { stopReason?: string } | undefined;
        finalText = messageChunks.join("").trim();
        onEvent({ kind: "done", arg: finalText.slice(0, 80) || stop?.stopReason, seconds: elapsed(started) });
        finish(true, finalText);
      });
    };
    void start().catch((err) => {
      onEvent({ kind: "failed", arg: String(err) });
      finish(false, "");
    });

    child.stdout.setEncoding("utf8");
    child.stdout.on("data", (chunk: string) => {
      buffer += chunk;
      let idx: number;
      while ((idx = buffer.indexOf("\n")) >= 0) {
        const line = buffer.slice(0, idx);
        buffer = buffer.slice(idx + 1);
        handleMessage(line);
      }
    });
    child.stderr.setEncoding("utf8");
    child.stderr.on("data", () => { /* 适配器日志噪声忽略 */ });
    child.on("close", () => {
      onEvent({ kind: "failed", seconds: elapsed(started) });
      finish(false, "");
    });
    child.on("error", (err) => {
      onEvent({ kind: "failed", arg: err.message });
      finish(false, "");
    });

    function handleMessage(line: string): void {
      const msg = parseLine(line);
      if (msg === null) return;
      if (msg.kind === "response" && msg.id !== undefined) {
        pending.get(msg.id)?.(msg.result, msg.error);
        pending.delete(msg.id);
        return;
      }
      if (msg.kind === "request" && msg.id !== undefined) {
        // server→client 请求必须应答（#175）：不回会让 agent 无限等待，整回合挂死
        if (msg.method === "session/request_permission") {
          const params = msg.params as { options?: AcpPermissionOption[] } | undefined;
          const optionId = pickPermissionOption(params?.options ?? [], ch.permission ?? "reject");
          const outcome = optionId === undefined
            ? { outcome: "cancelled" }
            : { outcome: "selected", optionId };
          send(buildResponse(msg.id, { outcome }));
        } else {
          send(buildResponse(msg.id, undefined, { code: -32601, message: `method not found: ${msg.method}` }));
        }
        return;
      }
      if (msg.kind === "notification" && msg.method === "session/update") {
        const ev = mapSessionUpdate(msg.params);
        if (ev) onEvent(ev);
      }
      // session/idle 等纯通知无响应义务，忽略
    }

    function mapSessionUpdate(params: unknown): AgentEvent | null {
      const update = (params as { update?: Record<string, unknown> } | undefined)?.update;
      if (update === undefined) return null;
      const kind = update["sessionUpdate"] ?? update["kind"];
      if (kind === "agent_message_chunk") {
        const content = update["content"] as { text?: string } | undefined;
        const text = content?.text;
        if (text === undefined) return null;
        messageChunks.push(text);
        return { kind: "thinking", arg: truncate(text) };
      }
      if (kind === "agent_thought_chunk") {
        // 思考流（#175，DSH 实测载荷）：只做进度展示，不进最终文本
        const content = update["content"] as { text?: string } | undefined;
        if (content?.text === undefined) return null;
        return { kind: "thinking", arg: truncate(content.text) };
      }
      if (kind === "tool_call") {
        const raw = update["rawInput"] as { cmd?: string } | undefined;
        const title = update["title"] as string | undefined;
        return { kind: "tool", arg: title ?? raw?.cmd ?? "tool" };
      }
      if (kind === "plan") return { kind: "thinking", arg: truncate(JSON.stringify(update["plan"])) };
      return null;
    }
  });
}

/** ACP session/request_permission 的选项形状（agentclientprotocol.com v1；DSH 实测字段一致）。 */
export interface AcpPermissionOption {
  optionId?: string;
  kind?: string;
  name?: string;
}

/**
 * 权限选项挑选（纯函数，可测）：allow → 只挑 allow_once（绝不选 allow_always——
 * 不替用户写持久授权）；reject → reject_once 优先、其余 reject_* 次之；
 * 无匹配返回 undefined（调用方回 cancelled）。
 */
export function pickPermissionOption(
  options: AcpPermissionOption[],
  policy: "allow" | "reject",
): string | undefined {
  if (policy === "allow") {
    return options.find((o) => o.kind === "allow_once")?.optionId;
  }
  return options.find((o) => o.kind === "reject_once")?.optionId
    ?? options.find((o) => typeof o.kind === "string" && o.kind.startsWith("reject"))?.optionId;
}

/**
 * spawn 形态分派（#175）：resolvedExe 以 .cmd/.bat 结尾（如 DSH 的 dsh.cmd）时经 cmd.exe
 * 间接执行。引号形态是实测结论：`cmd /d /s /c ""exe" args"`——/s 使 cmd 按规则 2 剥掉
 * 首尾一对引号，内层引号保留，含空格路径（"DeepSeek Harness"）不断裂；配
 * windowsVerbatimArguments 防止 node 二次转义。其余按普通 exe 直接 spawn。
 */
export function buildSpawn(
  command: string,
  argList: string[],
  resolvedExe?: string | null,
): { file: string; argv: string[]; verbatim: boolean } {
  const exe = resolvedExe ?? command;
  if (/\.cmd$/i.test(exe) || /\.bat$/i.test(exe)) {
    const comspec = process.env.COMSPEC ?? "cmd.exe";
    const inner = [`"${exe}"`, ...argList].join(" ");
    return { file: comspec, argv: ["/d", "/s", "/c", `"${inner}"`], verbatim: true };
  }
  return { file: exe, argv: argList, verbatim: false };
}

function truncate(s: string, max = 80): string {
  const t = s.replace(/[\r\n]+/g, " ").trim();
  return t.length <= max ? t : t.slice(0, max) + "…";
}

function elapsed(startMs: number): number {
  return Math.round((Date.now() - startMs) / 100) / 10;
}
