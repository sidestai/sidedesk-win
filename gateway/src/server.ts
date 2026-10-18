import { createServer, type IncomingMessage, type ServerResponse } from "node:http";
import { AGENTS, findAgent, installedAgents, resolveExe } from "./registry.ts";
import { looksLikeTask, route, stripPrefix, type RouteDecision } from "./router.ts";
import { classifyTask } from "./router/classifier.ts";
import { jevFromEnv } from "./router/jev.ts";
import { openJevFromEnv } from "./router/openjev.ts";
import { recentCalls } from "./observability/calllog.ts";
import { runAcp } from "./channels/acp.ts";
import { runCli, type AgentEvent, SSE_DATA_PREFIX } from "./channels/cli.ts";
import { runMcp } from "./channels/mcp.ts";
import { assembleContext } from "./context/assembler.ts";
import { readMaterials, recallMemory } from "./context/memory.ts";
import { runChat, type ChatConfig } from "./chat/chat.ts";
import { createSession, disposeSession, getSession, listSessions, promptSession, respondPermission, sessionEngines, type Session } from "./sessions/manager.ts";
import { cancelJob, complete, newJob, pushEvent, type Job } from "./jobs.ts";
import { checkAgainstOpen, loadConfig } from "./dedup/check.ts";

/**
 * 网关 HTTP 服务（零依赖，node:http）：
 *   GET  /health              → { ok, agents }（宿主探活）
 *   POST /route   {text}      → { decision | null }（纯路由，不执行）
 *   POST /dispatch {text}     → { jobId }（异步执行，通道按注册表优先级逐级回退）
 *   GET  /jobs/:id            → SSE 事件流（回放 + 实时，data: {AgentEvent JSON}）
 *   DELETE /jobs/:id          → 取消任务（杀通道子进程 + cancelled 终帧，#435）
 *   POST /dedup/check         → { matches }（issue 查重，#583；同步返回，见下方注释）
 * 端口：--port 参数，默认 19701。
 */

const jobs = new Map<string, Job>();

function readBody(req: IncomingMessage): Promise<string> {
  return new Promise((resolve) => {
    const parts: Buffer[] = [];
    req.on("data", (c: Buffer) => parts.push(c));
    req.on("end", () => resolve(Buffer.concat(parts).toString("utf8")));
  });
}

function json(res: ServerResponse, code: number, body: unknown): void {
  const text = JSON.stringify(body);
  res.writeHead(code, { "Content-Type": "application/json; charset=utf-8" });
  res.end(text);
}

async function runJob(
  job: Job,
  text: string,
  decisionPre: RouteDecision | null = null,
  env?: Record<string, string>,
  assembled?: string,
  mode: "chat" | "agent" | "paste" = "agent",
  chatCfg?: ChatConfig,
): Promise<void> {
  // paste 路径（#80）：普通听写——完job即返，不调 LLM 不起 agent，宿主照常粘贴
  if (mode === "paste") {
    complete(job, { ok: true, result: text, seconds: 0 });
    return;
  }
  // chat 路径：内部装配的提示词直连 LLM API（不经过 agent 通道）
  if (mode === "chat") {
    if (chatCfg === undefined || chatCfg.apiKey.length === 0) {
      pushEvent(job, { kind: "failed", arg: "no chat provider key configured" });
      complete(job, { ok: false, result: "", seconds: 0 });
      return;
    }
    const r = await runChat(chatCfg, assembled ?? text, (ev) => pushEvent(job, ev));
    if (!job.cancelled) complete(job, r); // 取消时终态已落定（#435）
    return;
  }
  const decision = decisionPre ?? route(text, installedAgents().map((a) => a.id));
  if (decision === null) {
    job.events.push({ kind: "failed", arg: "no agent installed" });
    complete(job, { ok: false, result: "", seconds: 0 });
    return;
  }
  const agent = AGENTS.find((a) => a.id === decision.agentId);
  if (agent === undefined) {
    complete(job, { ok: false, result: "", seconds: 0 });
    return;
  }
  // 通道逐级回退：注册表顺序（ACP > CLI）；任一通道启动失败换下一个。
  // 信号用 job 级（#435）：DELETE /jobs/:id 取消时中止当前通道，且取消态短路回退（不打下一级）
  for (const ch of agent.channels) {
    if (job.cancelled) return;
    const signal = job.abort!.signal;
    try {
      const onEvent = (ev: AgentEvent) => pushEvent(job, ev);
      // 送通道的是装配后的完整提示词（含记忆召回等段）；决策里的裸任务文本仅用于路由
      const prompt = assembled ?? decision.taskText;
      // acp 通道先做双路解析（PATH + resolveDirs，#175）；cli/mcp 仍由适配器自解析
      const result =
        ch.kind === "acp"
          ? await runAcp(ch, prompt, onEvent, signal, env, resolveExe([ch.command], agent.resolveDirs))
          : ch.kind === "mcp"
            ? await runMcp(ch.command, ch.args, prompt, onEvent, signal, env)
            : await runCli(ch, prompt, onEvent, signal, env);
      if (job.cancelled) return; // 被取消：终态已由 cancelJob 落定，不回退不覆盖
      if (result.ok || ch === agent.channels[agent.channels.length - 1]) {
        complete(job, result);
        return;
      }
      pushEvent(job, { kind: "thinking", arg: `channel ${ch.kind} failed, falling back` });
    } catch (err) {
      if (ch === agent.channels[agent.channels.length - 1]) {
        pushEvent(job, { kind: "failed", arg: String(err) });
        complete(job, { ok: false, result: "", seconds: 0 });
        return;
      }
    }
  }
}

/**
 * 会话 SSE（#363）：与 sseJob 同泵型，两点差异——
 * 会话是长命对象（无 done 即收束的概念），流持续到**客户端断开**或**会话被释放**（cancelled 终态帧后关流）；
 * 游标按连接独立（session 自身不记 cursor），重连即全量回放（事件全量在 session.events）。
 */
function sseSession(req: IncomingMessage, res: ServerResponse, s: Session): void {
  res.writeHead(200, {
    "Content-Type": "text/event-stream; charset=utf-8",
    "Cache-Control": "no-cache",
    Connection: "keep-alive",
  });
  let cursor = 0;
  let closed = false;
  const close = () => {
    if (closed) return;
    closed = true;
    try { res.end(); } catch { /* 已断 */ }
  };
  req.on("close", close);
  const pump = () => {
    if (closed) return;
    while (cursor < s.events.length) {
      const ev = s.events[cursor]!;
      cursor++;
      res.write(`${SSE_DATA_PREFIX}${JSON.stringify(ev)}\n\n`);
      // 会话终态（释放/崩溃）：把最后一帧送出去再关流，不让客户端空等
      if (ev.kind === "cancelled" || (ev.kind === "failed" && s.disposed)) {
        close();
        return;
      }
    }
    if (s.disposed) {
      close();
      return;
    }
    s.waiters.push(pump);
  };
  pump();
}

function sseJob(res: ServerResponse, job: Job): void {
  res.writeHead(200, {
    "Content-Type": "text/event-stream; charset=utf-8",
    "Cache-Control": "no-cache",
    Connection: "keep-alive",
  });
  const pump = () => {
    while (job.cursor < job.events.length) {
      res.write(`${SSE_DATA_PREFIX}${JSON.stringify(job.events[job.cursor])}\n\n`);
      job.cursor++;
    }
    if (job.done) {
      res.write(`event: end\n${SSE_DATA_PREFIX}${JSON.stringify(job.result)}\n\n`);
      res.end();
      return;
    }
    job.waiters.push(pump);
  };
  pump();
}

const server = createServer(async (req, res) => {
  const url = req.url ?? "/";
  try {
    if (req.method === "GET" && url.startsWith("/llm-calls")) {
      // 调用参数审计（#69）：最近 N 条 LLM 调用的完整参数/用量/延迟（?n=50）
      const n = Number(new URLSearchParams(url.split("?")[1] ?? "").get("n") ?? "20");
      json(res, 200, { calls: recentCalls(Number.isFinite(n) && n > 0 ? n : 20) });
      return;
    }
    if (req.method === "GET" && url === "/health") {
      // sessionEngines（#363）：已安装且声明会话通道的引擎——宿主 Agent 模式引擎选择器的数据源
      json(res, 200, { ok: true, agents: installedAgents().map((a) => a.id), sessionEngines: sessionEngines() });
      return;
    }
    // ---------- 交互会话 API（#363，与 /dispatch 并存：一次性任务链路不动） ----------
    if (req.method === "GET" && url === "/sessions") {
      // 会话列表（批 3）：会话持久化/恢复 UI 数据源
      json(res, 200, { sessions: listSessions() });
      return;
    }
    if (req.method === "POST" && url === "/sessions") {
      // resume（#592）：引擎侧会话 id——带上即恢复该会话（未声明 resumeArgs 的引擎返回 resume_unsupported）
      const body = JSON.parse((await readBody(req)) || "{}") as { engine?: string; cwd?: string; resume?: string };
      if (typeof body.engine !== "string" || body.engine.length === 0) {
        json(res, 400, { error: "engine required" });
        return;
      }
      const r = createSession(body.engine, body.cwd, body.resume);
      if (!r.ok) {
        // 结构化原因码：宿主映射人话（未装引擎 ≠ 引擎不支持会话 ≠ 引擎不存在 ≠ 该引擎不支持恢复）
        json(res, r.error === "engine_not_installed" ? 503 : 400, { error: r.error });
        return;
      }
      json(res, 200, { sessionId: r.session.id, engine: r.session.engine });
      return;
    }
    const sessMatch = /^\/sessions\/([\w-]+)(\/prompt|\/events|\/permission)?$/.exec(url);
    if (sessMatch !== null) {
      const id = sessMatch[1]!;
      const sub = sessMatch[2] ?? "";
      if (req.method === "POST" && sub === "/prompt") {
        const body = JSON.parse((await readBody(req)) || "{}") as { text?: string };
        if (typeof body.text !== "string" || body.text.trim().length === 0) {
          json(res, 400, { error: "text required" });
          return;
        }
        const r = promptSession(id, body.text);
        if (r === "not_found") json(res, 404, { error: "session not found" });
        else if (r === "busy") json(res, 409, { error: "turn in progress" });
        else json(res, 200, { ok: true });
        return;
      }
      if (req.method === "POST" && sub === "/permission") {
        // 权限确认应答（批 3）：{ requestId, optionId|null }——null = 用户取消
        const body = JSON.parse((await readBody(req)) || "{}") as { requestId?: string; optionId?: string | null };
        if (typeof body.requestId !== "string" || body.requestId.length === 0) {
          json(res, 400, { error: "requestId required" });
          return;
        }
        const ok = respondPermission(id, body.requestId, body.optionId ?? null);
        if (!ok) json(res, 404, { error: "session not found" });
        else json(res, 200, { ok: true });
        return;
      }
      if (req.method === "GET" && sub === "/events") {
        const s = getSession(id);
        if (s === undefined) {
          json(res, 404, { error: "session not found" });
          return;
        }
        sseSession(req, res, s);
        return;
      }
      if (req.method === "DELETE" && sub === "") {
        json(res, 200, { ok: disposeSession(id) });
        return;
      }
    }
    // issue 查重（#583）：同步返回而非走 job/SSE——一次检查是"读语料 + 算余弦"，
    // 本地后端毫秒级、云端后端一名 issue 的往返，没有需要流式上报的中间状态。
    // token 由调用方经 body 传入（宿主自己的凭据），缺省回落进程环境——
    // 这是回环地址上的本地服务，凭据不出本机。
    if (req.method === "POST" && url === "/dedup/check") {
      const body = JSON.parse((await readBody(req)) || "{}") as {
        title?: string;
        body?: string;
        number?: number;
        repo?: string;
        token?: string;
      };
      const repo = body.repo ?? process.env["GITHUB_REPOSITORY"] ?? "";
      const token = body.token ?? process.env["GH_TOKEN"] ?? process.env["GITHUB_TOKEN"] ?? "";
      if (repo.length === 0 || token.length === 0) {
        json(res, 400, { error: "repo 与 token 必填（body 或 GITHUB_REPOSITORY/GH_TOKEN）" });
        return;
      }
      if (body.number === undefined && (body.title ?? "").length === 0) {
        json(res, 400, { error: "title 或 number 必填" });
        return;
      }
      try {
        const r = await checkAgainstOpen({ title: body.title ?? "", body: body.body, number: body.number }, loadConfig(), {
          repo,
          token,
        });
        json(res, 200, r);
      } catch (err) {
        json(res, 502, { error: String(err) }); // 语料/后端不可用：不是宿主的请求错，502 更贴切
      }
      return;
    }
    if (req.method === "POST" && url === "/route") {
      const body = JSON.parse((await readBody(req)) || "{}") as { text?: string };
      json(res, 200, { task: looksLikeTask(body.text), decision: route(body.text ?? "", installedAgents().map((a) => a.id)) });
      return;
    }
    if (req.method === "POST" && url === "/dispatch") {
      const body = JSON.parse((await readBody(req)) || "{}") as {
        text?: string;
        env?: Record<string, string>;
        context?: { memory?: string; materials?: string };
        chat?: { provider: string; apiKey: string; model?: string; baseUrl?: string };
      };
      const installed = installedAgents().map((a) => a.id);
      const text = body.text ?? "";
      // 分类链：JEV → NanoJev → deepseek-flash → 正则。
      // 官方 JEV 门控（用户定向）：仅当客户具备 Codex/OpenAI（装了 codex 或配了 openai key）才启用；
      // 平时走内置 NanoJev（零成本本地决策层）
      const hasOpenAi = installed.includes("codex") || (body.chat?.provider === "openai" && (body.chat?.apiKey?.length ?? 0) > 0);
      const cls = await classifyTask(
        { text, installedIds: installed },
        { jev: hasOpenAi ? jevFromEnv() : null, openjev: openJevFromEnv(), chat: body.chat ?? null },
      );
      const mode = cls.mode;
      const decision = mode === "agent" ? route(text, installed) : null;
      const job = newJob(crypto.randomUUID());
      jobs.set(job.id, job);
      // 上下文装配（#69）：固定七段分层拼装完整提示词（段清单随响应回带，便于调试观测）
      const agentDef = decision === null ? undefined : findAgent(decision.agentId);
      // 双路径（#69 架构）：chat → 内部装配上下文（记忆召回 + 物料）调 LLM API；
      // agent（执行/开发）→ claude CLI 自带记忆文件，只送裸任务文本（不注入记忆段）
      const taskText = decision?.taskText ?? stripPrefix(text);
      const assembled =
        mode === "chat"
          ? assembleContext({ /* #80 chat 才装配上下文 */
              task: taskText,
              // 记忆与物料由边车直读 md + sqlite（记忆层存储即事实源，不经宿主中转）
              memory: body.context?.memory ?? recallMemory(taskText) ?? undefined,
              materials: body.context?.materials ?? readMaterials() ?? undefined,
            })
          : mode === "agent"
            ? { prompt: taskText, sections: ["task/user"] }
            : { prompt: "", sections: [] }; // paste：无事可装
      json(res, 200, {
        jobId: job.id,
        mode,
        classify: { source: cls.source, confidence: cls.confidence, jevGated: hasOpenAi },
        sections: assembled.sections,
        decision:
          decision === null
            ? null
            : {
                agentId: decision.agentId,
                displayName: findAgent(decision.agentId)?.displayName ?? decision.agentId,
                channelKind: decision.channelKind,
              },
      });
      void runJob(job, taskText, decision, body.env, assembled.prompt, mode, body.chat);
      return;
    }
    const jobMatch = /^\/jobs\/([\w-]+)$/.exec(url);
    if (jobMatch !== null) {
      const job = jobs.get(jobMatch[1]!);
      if (job === undefined) {
        json(res, 404, { error: "job not found" });
        return;
      }
      if (req.method === "GET") {
        sseJob(res, job);
        return;
      }
      // 取消一次性任务（#435）：杀通道子进程（abort 信号）+ cancelled 终帧；已完成/已取消幂等回 false
      if (req.method === "DELETE") {
        json(res, 200, { ok: cancelJob(job) });
        return;
      }
    }
    json(res, 404, { error: "not found" });
  } catch (err) {
    json(res, 500, { error: String(err) });
  }
});

// 端口必填（ADR-0013）：此前这里有第二份默认值 19701，与宿主 tuning.json 各写一份必然漂移。
// 宿主 Always 传 --port；漏传即 fail-fast，好过静默听错端口
const port = (() => {
  const i = process.argv.indexOf("--port");
  if (i < 0 || process.argv[i + 1] === undefined || !Number(process.argv[i + 1])) {
    process.stderr.write("[agent-gateway] missing --port <n> (host passes tuning.json gateway.port)\n");
    process.exit(1);
  }
  return Number(process.argv[i + 1]);
})();

server.listen(port, "127.0.0.1", () => {
  process.stdout.write(`[agent-gateway] listening on 127.0.0.1:${port}\n`);
});
