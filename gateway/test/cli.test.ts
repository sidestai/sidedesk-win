import assert from "node:assert/strict";
import { test } from "node:test";
import { claudePermissionArgs, parseClaudeStreamLine } from "../src/channels/cli.ts";
import { AGENTS, findAgent } from "../src/registry.ts";

test("claude stream-json：init/工具/文本/结果 各形态", () => {
  assert.deepEqual(parseClaudeStreamLine('{"type":"system","subtype":"init"}'), { kind: "started" });
  const tool = parseClaudeStreamLine(
    '{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Bash","input":{}}]}}',
  );
  assert.equal(tool?.kind, "tool");
  assert.equal(tool?.arg, "Bash");
  const text = parseClaudeStreamLine(
    '{"type":"assistant","message":{"content":[{"type":"text","text":"正在分析"}]}}',
  );
  assert.equal(text?.kind, "thinking");
  assert.equal(text?.arg, "正在分析");
  const done = parseClaudeStreamLine(
    '{"type":"result","subtype":"success","result":"完成","duration_ms":12345,"num_turns":4}',
  );
  assert.equal(done?.kind, "done");
  assert.equal(done?.seconds, 12.3);
  assert.equal(done?.turns, 4);
  const fail = parseClaudeStreamLine('{"type":"result","subtype":"error_during_execution","result":"boom"}');
  assert.equal(fail?.kind, "failed");
});

test("claude stream-json：噪声行返回 null", () => {
  assert.equal(parseClaudeStreamLine(""), null);
  assert.equal(parseClaudeStreamLine("npm warn something"), null);
  assert.equal(parseClaudeStreamLine('{"type":"stream_event"}'), null);
});

test("注册表：claude 仅 CLI（用户约束），qoder/trae/gemini 首选 ACP，ID 唯一", () => {
  const ids = AGENTS.map((a) => a.id);
  assert.equal(new Set(ids).size, ids.length);
  const claude = findAgent("claude")!;
  assert.equal(claude.channels.length, 1);
  assert.equal(claude.channels[0]!.kind, "cli");
  assert.equal(findAgent("qoder")!.channels[0]!.kind, "acp");
  assert.equal(findAgent("trae")!.channels[0]!.kind, "acp");
  assert.equal(findAgent("gemini")!.channels[0]!.kind, "acp");
  // 全表无 MCP 绑定（v1 预留）
  assert.equal(AGENTS.every((a) => a.channels.every((c) => c.kind !== "mcp")), true);
});

test("#77 权限档参数：档位映射与非法值回退", () => {
  assert.deepEqual(claudePermissionArgs("default"), []);
  assert.deepEqual(claudePermissionArgs(""), []);
  assert.deepEqual(claudePermissionArgs("not-a-mode"), []);
  assert.deepEqual(claudePermissionArgs("acceptEdits"), ["--permission-mode=acceptEdits"]);
  assert.deepEqual(claudePermissionArgs(" plan "), ["--permission-mode=plan"]);
  // bypassPermissions 仅经 tuning.json 显式开启（高风险，代码不默认给）
  assert.deepEqual(claudePermissionArgs("bypassPermissions"), ["--permission-mode=bypassPermissions"]);
});
