import assert from "node:assert/strict";
import { test } from "node:test";
import { buildUserFrame, parseClaudeSessionLine } from "../src/sessions/claude.ts";
import { SESSION_EVENT_KINDS } from "../src/sessions/types.ts";
import { findAgent } from "../src/registry.ts";

test("会话事件解析：init 携带引擎会话 id（恢复锚点）", () => {
  const ev = parseClaudeSessionLine('{"type":"system","subtype":"init","session_id":"abc-123"}');
  assert.deepEqual(ev, { kind: "session_init", arg: "abc-123" });
  assert.equal(parseClaudeSessionLine('{"type":"system","subtype":"other"}'), null);
});

test("会话事件解析：文本块不截断（与一次性通道的 80 字符截断相区别）", () => {
  const long = "长".repeat(500);
  const ev = parseClaudeSessionLine(
    JSON.stringify({ type: "assistant", message: { content: [{ type: "text", text: long }] } }),
  );
  assert.equal(ev?.kind, "text_delta");
  assert.equal(ev?.arg, long);
});

test("会话事件解析：工具块优先显形，多工具合并为名清单", () => {
  const ev = parseClaudeSessionLine(
    '{"type":"assistant","message":{"content":[{"type":"text","text":"先读文件"},{"type":"tool_use","name":"Read","input":{}},{"type":"tool_use","name":"Grep","input":{}}]}}',
  );
  assert.equal(ev?.kind, "tool_call");
  assert.equal(ev?.arg, "Read, Grep");
});

test("会话事件解析：result 成功/失败双形态 + 噪声行", () => {
  const done = parseClaudeSessionLine(
    '{"type":"result","subtype":"success","result":"改完了","duration_ms":23456,"num_turns":2}',
  );
  assert.equal(done?.kind, "done");
  assert.equal(done?.arg, "改完了");
  assert.equal(done?.seconds, 23.5);
  assert.equal(done?.turns, 2);
  assert.equal(
    parseClaudeSessionLine('{"type":"result","subtype":"error_during_execution","result":"炸了"}')?.kind,
    "failed",
  );
  assert.equal(parseClaudeSessionLine(""), null);
  assert.equal(parseClaudeSessionLine("not json"), null);
  assert.equal(parseClaudeSessionLine('{"type":"stream_event"}'), null);
});

test("用户帧：stream-json 输入契约形态（type=user + content 数组）", () => {
  const frame = JSON.parse(buildUserFrame("你好")) as Record<string, unknown>;
  assert.equal(frame["type"], "user");
  const msg = frame["message"] as { role: string; content: Array<{ type: string; text: string }> };
  assert.equal(msg.role, "user");
  assert.equal(msg.content[0]!.type, "text");
  assert.equal(msg.content[0]!.text, "你好");
});

test("注册表：claude 声明会话通道（批 1 唯一），kind 合法", () => {
  const claude = findAgent("claude")!;
  assert.equal(claude.session?.kind, "claude-stream-json");
  assert.ok(claude.session!.args.includes("--input-format stream-json"));
  assert.ok(claude.session!.args.includes("--output-format stream-json"));
});

test("会话事件 kind 名单：七形态齐备（契约生成源）", () => {
  assert.deepEqual([...SESSION_EVENT_KINDS], [
    "session_init",
    "text_delta",
    "thinking",
    "tool_call",
    "done",
    "failed",
    "cancelled",
  ]);
});
