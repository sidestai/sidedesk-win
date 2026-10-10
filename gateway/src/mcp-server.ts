import { createInterface } from "node:readline";
import { pathToFileURL } from "node:url";
import { buildResponse, parseLine, type RpcMessage } from "./jsonrpc.ts";
import { checkAgainstOpen, loadConfig, scanOpen, type DedupDeps } from "./dedup/check.ts";
import { renderClusters, renderMatches } from "./dedup/report.ts";

/**
 * MCP 服务端（#583）：把查重能力以 stdio MCP 工具的形式暴露给编码工具，
 * 让"开 issue 前先查重"这一步能落在工具调用上，而不是靠人记得去翻列表。
 *
 * 与 channels/mcp.ts 的分工：那个是**客户端**（把任务投给别人的 MCP 服务），
 * 这个是**服务端**（把自己的能力交给编码工具调）。方向相反，共用的只有 jsonrpc.ts 的帧构造与解析。
 *
 * 零依赖：协议只有四个方法（initialize / tools/list / tools/call / ping），
 * 用边车既有的 ndjson JSON-RPC 实现足够，不引 MCP SDK。
 *
 * 启动：`node gateway/src/mcp-server.ts`（MCP 客户端配置见 docs/issue-dedup.md）
 * 环境：GITHUB_REPOSITORY（缺省时用工具参数 repo）、GH_TOKEN/GITHUB_TOKEN。
 */

const PROTOCOL_VERSION = "2025-06-18";

export interface McpToolDef {
  name: string;
  description: string;
  inputSchema: Record<string, unknown>;
}

export const TOOLS: McpToolDef[] = [
  {
    name: "check_issue_duplicate",
    description:
      "在创建或修改 GitHub issue 前后，检查它与本仓库其它 open issue 是否重复（向量相似度）。" +
      "返回按相似度排序的候选列表与判定档（疑似重复/相关）。**这是提示不是判定**：由你阅读候选后决定。" +
      "建议在准备创建 issue 时先调用，若已有高度相似的 open issue，改为在旧 issue 下补充信息。",
    inputSchema: {
      type: "object",
      properties: {
        title: { type: "string", description: "待检查的 issue 标题" },
        body: { type: "string", description: "待检查的 issue 正文（可选，但正文缺失会明显降低召回）" },
        number: { type: "number", description: "改为检查一条已存在的 issue（给了它就忽略 title/body）" },
        repo: { type: "string", description: "owner/name；缺省用 GITHUB_REPOSITORY" },
      },
      required: [],
    },
  },
  {
    name: "scan_open_issues",
    description:
      "全量扫描本仓库 open issue，返回互相判为重复的簇（含簇内最弱边相似度）。" +
      "用于定期复核：一个簇通常对应同一个待办的不同说法，值得合并到较早的那条。",
    inputSchema: { type: "object", properties: { repo: { type: "string" } }, required: [] },
  },
];

export interface McpDeps {
  repo: string;
  token: string;
  fetchImpl?: typeof fetch;
  /** 嵌入后端等配置覆盖（测试注入） */
  overrides?: Parameters<typeof loadConfig>[0];
}

export interface RpcReply {
  id?: number;
  result?: unknown;
  error?: { code: number; message: string };
}

/** 处理一条 JSON-RPC 消息。返回 null = 无需应答（通知，或不可识别的输入）。 */
export async function handleMessage(msg: RpcMessage, deps: McpDeps): Promise<RpcReply | null> {
  if (msg.kind === "notification") return null; // notifications/initialized 等：无应答
  if (msg.kind !== "request" || msg.id === undefined) return null;
  const id = msg.id;
  const params = (msg.params ?? {}) as Record<string, unknown>;
  switch (msg.method) {
    case "initialize":
      return {
        id,
        result: {
          protocolVersion: PROTOCOL_VERSION,
          capabilities: { tools: {} },
          serverInfo: { name: "sidedesk-issue-dedup", version: "0.1.0" },
        },
      };
    case "ping":
      return { id, result: {} };
    case "tools/list":
      return { id, result: { tools: TOOLS } };
    case "tools/call":
      return await callTool(id, params, deps);
    default:
      return { id, error: { code: -32601, message: `method not found: ${msg.method ?? ""}` } };
  }
}

async function callTool(id: number, params: Record<string, unknown>, deps: McpDeps): Promise<RpcReply> {
  const name = typeof params["name"] === "string" ? params["name"] : "";
  const args = (typeof params["arguments"] === "object" && params["arguments"] !== null ? params["arguments"] : {}) as Record<string, unknown>;
  const repo = typeof args["repo"] === "string" && args["repo"].length > 0 ? args["repo"] : deps.repo;
  if (repo.length === 0) {
    return text(id, "未指定仓库：请在 MCP 服务配置里设 GITHUB_REPOSITORY，或在调用参数里给 repo。", true);
  }
  if (deps.token.length === 0) {
    return text(id, "缺少 token：请在 MCP 服务配置里设 GH_TOKEN/GITHUB_TOKEN（需要 repo 读权限）。", true);
  }
  const cfg = loadConfig(deps.overrides ?? {});
  const ddeps: DedupDeps = { repo, token: deps.token, fetchImpl: deps.fetchImpl };

  try {
    if (name === "check_issue_duplicate") {
      const title = typeof args["title"] === "string" ? args["title"] : "";
      const number = typeof args["number"] === "number" ? args["number"] : undefined;
      if (number === undefined && title.length === 0) return text(id, "需要 title 或 number。", true);
      const body = typeof args["body"] === "string" ? args["body"] : undefined;
      const r = await checkAgainstOpen({ title, body, number }, cfg, ddeps);
      const md = renderMatches({ title, number }, r.matches, {
        embedderId: r.embedderId,
        corpusSize: r.corpusSize,
        notes: r.notes,
        thresholds: cfg.thresholds,
      });
      const dup = r.matches.filter((m) => m.verdict === "duplicate").map((m) => m.number);
      const summary = dup.length > 0 ? `疑似重复：${dup.map((n) => `#${n}`).join("、")}` : "未发现重复档命中。";
      return text(id, `${summary}\n\n${md}`);
    }
    if (name === "scan_open_issues") {
      const r = await scanOpen(cfg, ddeps);
      return text(id, renderClusters(r.clusters, { embedderId: r.embedderId, corpusSize: r.corpusSize, notes: r.notes, thresholds: cfg.thresholds }));
    }
    return { id, error: { code: -32602, message: `unknown tool: ${name}` } };
  } catch (err) {
    // 工具失败按 MCP 约定回 isError 文本，而不是 JSON-RPC error：让调用方能读到人话原因
    return text(id, `查重失败：${(err as Error).message}`, true);
  }
}

function text(id: number, body: string, isError = false): RpcReply {
  return { id, result: { content: [{ type: "text", text: body }], ...(isError ? { isError: true } : {}) } };
}

function depsFromEnv(env: NodeJS.ProcessEnv): McpDeps {
  return {
    repo: env["GITHUB_REPOSITORY"] ?? env["SD_DEDUP_REPO"] ?? "",
    token: env["GH_TOKEN"] ?? env["GITHUB_TOKEN"] ?? "",
  };
}

/** stdio 主循环：逐行读 JSON-RPC，逐行回帧。 */
export function serve(env: NodeJS.ProcessEnv = process.env): void {
  const deps = depsFromEnv(env);
  const rl = createInterface({ input: process.stdin });
  rl.on("line", (line) => {
    const msg = parseLine(line);
    if (msg === null) return;
    void handleMessage(msg, deps)
      .then((reply) => {
        if (reply === null) return;
        process.stdout.write(buildResponse(reply.id ?? 0, reply.result, reply.error) + "\n");
      })
      .catch((err: unknown) => {
        process.stderr.write(`[issue-dedup] ${String(err)}\n`);
      });
  });
}

const entry = process.argv[1];
if (entry !== undefined && import.meta.url === pathToFileURL(entry).href) {
  serve();
}
