import { createServer, type IncomingMessage, type ServerResponse } from "node:http";
import { AGENTS, findAgent, installedAgents } from "./registry.ts";
import { looksLikeTask, route, type RouteDecision } from "./router.ts";
import { runAcp } from "./channels/acp.ts";
import { runCli, type AgentEvent } from "./channels/cli.ts";
import { runMcp } from "./channels/mcp.ts";

/**
 * 网关 HTTP 服务（零依赖，node:http）：
 *   GET  /health              → { ok, agents }（宿主探活）
 *   POST /route   {text}      → { decision | null }（纯路由，不执行）
 *   POST /dispatch {text}     → { jobId }（异步执行，通道按注册表优先级逐级回退）
 *   GET  /jobs/:id            → SSE 事件流（回放 + 实时，data: {AgentEvent JSON}）
 * 端口：--port 参数，默认 19701。
 */

interface Job {
  id: string;
  events: AgentEvent[];
  cursor: number; // 已广播到的事件数（SSE 游标）
  done: boolean;
  result: { ok: boolean; result: string; seconds: number } | null;
  waiters: Array<() => void>;
}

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
): Promise<void> {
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
  // 通道逐级回退：注册表顺序（ACP > CLI）；任一通道启动失败换下一个
  for (const ch of agent.channels) {
    const ac = new AbortController();
    try {
      const onEvent = (ev: AgentEvent) => pushEvent(job, ev);
      const result =
        ch.kind === "acp"
          ? await runAcp(ch.command, ch.args, decision.taskText, onEvent, ac.signal, env)
          : ch.kind === "mcp"
            ? await runMcp(ch.command, ch.args, decision.taskText, onEvent, ac.signal, env)
            : await runCli(ch, decision.taskText, onEvent, ac.signal, env);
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

function pushEvent(job: Job, ev: AgentEvent): void {
  job.events.push(ev);
  wake(job);
}

function complete(job: Job, result: { ok: boolean; result: string; seconds: number }): void {
  job.result = result;
  job.done = true;
  wake(job);
}

function wake(job: Job): void {
  const ws = job.waiters;
  job.waiters = [];
  for (const w of ws) w();
}

function sseJob(res: ServerResponse, job: Job): void {
  res.writeHead(200, {
    "Content-Type": "text/event-stream; charset=utf-8",
    "Cache-Control": "no-cache",
    Connection: "keep-alive",
  });
  const pump = () => {
    while (job.cursor < job.events.length) {
      res.write(`data: ${JSON.stringify(job.events[job.cursor])}\n\n`);
      job.cursor++;
    }
    if (job.done) {
      res.write(`event: end\ndata: ${JSON.stringify(job.result)}\n\n`);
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
    if (req.method === "GET" && url === "/health") {
      json(res, 200, { ok: true, agents: installedAgents().map((a) => a.id) });
      return;
    }
    if (req.method === "POST" && url === "/route") {
      const body = JSON.parse((await readBody(req)) || "{}") as { text?: string };
      json(res, 200, { task: looksLikeTask(body.text), decision: route(body.text ?? "", installedAgents().map((a) => a.id)) });
      return;
    }
    if (req.method === "POST" && url === "/dispatch") {
      const body = JSON.parse((await readBody(req)) || "{}") as { text?: string; env?: Record<string, string> };
      const installed = installedAgents().map((a) => a.id);
      const decision = route(body.text ?? "", installed);
      const job: Job = { id: crypto.randomUUID(), events: [], cursor: 0, done: false, result: null, waiters: [] };
      jobs.set(job.id, job);
      json(res, 200, {
        jobId: job.id,
        decision:
          decision === null
            ? null
            : {
                agentId: decision.agentId,
                displayName: findAgent(decision.agentId)?.displayName ?? decision.agentId,
                channelKind: decision.channelKind,
              },
      });
      void runJob(job, body.text ?? "", decision, body.env);
      return;
    }
    const jobMatch = /^\/jobs\/([\w-]+)$/.exec(url);
    if (req.method === "GET" && jobMatch !== null) {
      const job = jobs.get(jobMatch[1]!);
      if (job === undefined) {
        json(res, 404, { error: "job not found" });
        return;
      }
      sseJob(res, job);
      return;
    }
    json(res, 404, { error: "not found" });
  } catch (err) {
    json(res, 500, { error: String(err) });
  }
});

const port = (() => {
  const i = process.argv.indexOf("--port");
  return i >= 0 && process.argv[i + 1] !== undefined ? Number(process.argv[i + 1]) : 19701;
})();

server.listen(port, "127.0.0.1", () => {
  process.stdout.write(`[agent-gateway] listening on 127.0.0.1:${port}\n`);
});
