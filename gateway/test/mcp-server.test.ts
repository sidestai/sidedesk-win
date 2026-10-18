import assert from "node:assert/strict";
import { test } from "node:test";
import { handleMessage, TOOLS, type McpDeps } from "../src/mcp-server.ts";
import type { RpcMessage } from "../src/jsonrpc.ts";

/**
 * MCP 服务端：只管协议形状与工具编排。语料仍走假 fetch，不联网。
 */

function jsonResp(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function row(n: number, title: string): Record<string, unknown> {
  return { number: n, title, body: "", updated_at: "t", html_url: `u${n}`, labels: [] };
}

const deps: McpDeps = { repo: "o/r", token: "t" };

function req(id: number, method: string, params?: unknown): RpcMessage {
  return { kind: "request", id, method, params };
}

test("initialize：回协议版本、tools 能力与服务名", async () => {
  const r = await handleMessage(req(1, "initialize", { protocolVersion: "2025-06-18" }), deps);
  assert.equal(r?.id, 1);
  const result = r?.result as { protocolVersion: string; capabilities: { tools: unknown }; serverInfo: { name: string } };
  assert.equal(result.protocolVersion, "2025-06-18");
  assert.ok(result.capabilities.tools !== undefined);
  assert.equal(result.serverInfo.name, "sidedesk-issue-dedup");
});

test("tools/list：暴露查重与全量扫描两个工具，各有 inputSchema", async () => {
  const r = await handleMessage(req(2, "tools/list"), deps);
  const tools = (r?.result as { tools: Array<{ name: string; inputSchema: unknown; description: string }> }).tools;
  assert.deepEqual(tools.map((t) => t.name), ["check_issue_duplicate", "scan_open_issues"]);
  assert.equal(tools.length, TOOLS.length);
  for (const t of tools) assert.ok(t.inputSchema !== undefined && t.description.length > 10);
});

test("通知（无 id）不应答——MCP 客户端发 notifications/initialized 后不该等到回帧", async () => {
  assert.equal(await handleMessage({ kind: "notification", method: "notifications/initialized" }, deps), null);
});

test("未知方法回 -32601（而不是静默无应答，否则客户端挂死）", async () => {
  const r = await handleMessage(req(3, "resources/list"), deps);
  assert.equal(r?.error?.code, -32601);
});

test("缺少 repo/token 时按工具结果回 isError 文本（让调用方读到人话原因）", async () => {
  const bare: McpDeps = { repo: "", token: "" };
  const r = await handleMessage(req(4, "tools/call", { name: "check_issue_duplicate", arguments: { title: "x" } }), bare);
  const content = (r?.result as { content: Array<{ text: string }>; isError?: boolean }).content;
  assert.equal((r?.result as { isError?: boolean }).isError, true);
  assert.match(content[0]!.text, /GITHUB_REPOSITORY|token/);
});

test("check_issue_duplicate：返回相似项摘要 + markdown 明细", async () => {
  const impl = (async () =>
    jsonResp([
      row(1, "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠"),
      row(2, "云盘同步冲突文件命名规则待定"),
    ])) as unknown as typeof fetch;
  const r = await handleMessage(
    req(5, "tools/call", {
      name: "check_issue_duplicate",
      arguments: { title: "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠", repo: "o/r" },
    }),
    { repo: "o/r", token: "t", fetchImpl: impl, overrides: { cachePath: "" } },
  );
  const text = (r?.result as { content: Array<{ text: string }> }).content[0]!.text;
  assert.match(text, /疑似重复：#1/);
  assert.match(text, /\| 相似度 \| 判定 \| issue \|/);
  assert.match(text, /提示不是判定/);
});

test("scan_open_issues：回簇列表", async () => {
  const impl = (async () =>
    jsonResp([row(1, "同一句话当作标题"), row(2, "同一句话当作标题")])) as unknown as typeof fetch;
  const r = await handleMessage(req(6, "tools/call", { name: "scan_open_issues", arguments: {} }), {
    repo: "o/r",
    token: "t",
    fetchImpl: impl,
    overrides: { cachePath: "" },
  });
  const text = (r?.result as { content: Array<{ text: string }> }).content[0]!.text;
  assert.match(text, /重复簇/);
  assert.match(text, /#1/);
});

test("未知工具名回 -32602", async () => {
  const r = await handleMessage(req(7, "tools/call", { name: "nope" }), deps);
  assert.equal(r?.error?.code, -32602);
});

test("语料不可用时回 isError 文本而非崩掉服务端（服务要继续可用）", async () => {
  const impl = (async () => new Response("rate limited", { status: 403 })) as unknown as typeof fetch;
  const r = await handleMessage(req(8, "tools/call", { name: "check_issue_duplicate", arguments: { title: "x" } }), {
    repo: "o/r",
    token: "t",
    fetchImpl: impl,
    overrides: { cachePath: "" },
  });
  assert.equal((r?.result as { isError?: boolean }).isError, true);
  assert.match((r?.result as { content: Array<{ text: string }> }).content[0]!.text, /403/);
});
