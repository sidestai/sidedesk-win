import assert from "node:assert/strict";
import { test } from "node:test";
import { buildPermissionRequestEvent, parseAcpSessionUpdate } from "../src/sessions/acp.ts";
import { buildUserFrame, parseClaudeSessionLine } from "../src/sessions/claude.ts";
import {
  buildOpencodePromptBody,
  parseOpencodeBusEvent,
  parseOpencodeListenPort,
  stripSseData,
} from "../src/sessions/opencode.ts";
import {
  buildPiPromptCommand,
  parsePiEvent,
  parsePiGetStateSessionId,
  parsePiPromptResponse,
} from "../src/sessions/pi.ts";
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

test("注册表：claude 声明会话通道（claude-stream-json），kind 合法", () => {
  const claude = findAgent("claude")!;
  assert.equal(claude.session?.kind, "claude-stream-json");
  assert.ok(claude.session!.args.includes("--input-format stream-json"));
  assert.ok(claude.session!.args.includes("--output-format stream-json"));
});

test("注册表：批 2 引擎 pi / opencode 声明会话通道", () => {
  const pi = findAgent("pi")!;
  assert.equal(pi.session?.kind, "pi-rpc");
  assert.ok(pi.session!.args.includes("--mode rpc"));
  const oc = findAgent("opencode")!;
  assert.equal(oc.session?.kind, "opencode-http");
  assert.ok(oc.session!.args.includes("serve"));
});

test("注册表：批 3 引擎 dsh 声明 ACP 会话通道（promptBlocks=true）", () => {
  const dsh = findAgent("dsh")!;
  assert.equal(dsh.session?.kind, "acp");
  assert.equal(dsh.session!.promptBlocks, true);
  assert.ok(dsh.session!.args.includes("--profile acp"));
});

test("pi 事件解析：text_delta/thinking_delta 增量直上抛，噪声行返 null", () => {
  const text = parsePiEvent(
    '{"type":"message_update","usage":{},"assistantMessageEvent":{"type":"text_delta","contentIndex":0,"delta":"你好"}}',
  );
  assert.deepEqual(text, { kind: "text_delta", arg: "你好" });
  const think = parsePiEvent(
    '{"type":"message_update","usage":{},"assistantMessageEvent":{"type":"thinking_delta","contentIndex":0,"delta":"想想"}}',
  );
  assert.deepEqual(think, { kind: "thinking", arg: "想想" });
  assert.equal(parsePiEvent('{"type":"turn_start"}'), null);
  assert.equal(parsePiEvent("not json"), null);
  assert.equal(parsePiEvent(""), null);
});

test("pi 事件解析：tool_execution_start 显形工具名；toolcall_start（提案）不显形", () => {
  assert.deepEqual(parsePiEvent('{"type":"tool_execution_start","toolCallId":"c1","toolName":"bash","args":{}}'), {
    kind: "tool_call",
    arg: "bash",
  });
  assert.equal(
    parsePiEvent('{"type":"message_update","assistantMessageEvent":{"type":"toolcall_start","contentIndex":1,"id":"c1","toolName":"bash"}}'),
    null,
  );
});

test("pi 事件解析：agent_settled 为真终态 done；agent_end 非终态", () => {
  assert.deepEqual(parsePiEvent('{"type":"agent_settled"}'), { kind: "done" });
  assert.equal(parsePiEvent('{"type":"agent_end","messages":[],"willRetry":true}'), null);
});

test("pi prompt 响应：success:false → failed；disposition handled → done；started/queued → null", () => {
  const rejected = parsePiPromptResponse('{"id":"p1","type":"response","command":"prompt","success":false,"error":"模型未配置"}');
  assert.equal(rejected?.kind, "failed");
  assert.equal(rejected?.arg, "模型未配置");
  const handled = parsePiPromptResponse('{"id":"p1","type":"response","command":"prompt","success":true,"data":{"disposition":"handled"}}');
  assert.deepEqual(handled, { kind: "done" });
  assert.equal(
    parsePiPromptResponse('{"id":"p1","type":"response","command":"prompt","success":true,"data":{"disposition":"started"}}'),
    null,
  );
  assert.equal(parsePiPromptResponse('{"type":"agent_settled"}'), null);
});

test("pi get_state 响应：提取 sessionId 作 session_init 锚点", () => {
  assert.equal(
    parsePiGetStateSessionId('{"id":"t1","type":"response","command":"get_state","success":true,"data":{"sessionId":"01a1-abc","messageCount":0}}'),
    "01a1-abc",
  );
  assert.equal(parsePiGetStateSessionId('{"id":"t1","type":"response","command":"get_state","success":false,"error":"x"}'), null);
  assert.equal(parsePiGetStateSessionId('{"type":"agent_settled"}'), null);
});

test("pi 用户帧：prompt 命令契约形态（id + type + message）", () => {
  const frame = JSON.parse(buildPiPromptCommand("p-1", "你好")) as Record<string, unknown>;
  assert.equal(frame["id"], "p-1");
  assert.equal(frame["type"], "prompt");
  assert.equal(frame["message"], "你好");
});

test("opencode 总线事件：TextPart 累计全文自算增量（按 part id 记账）", () => {
  const lens = new Map<string, number>();
  const first = parseOpencodeBusEvent(
    '{"id":"evt_1","type":"message.part.updated","properties":{"sessionID":"ses_1","part":{"id":"prt_1","type":"text","text":"你好"},"time":1}}',
    lens,
  );
  assert.deepEqual(first, { kind: "text_delta", arg: "你好" });
  const second = parseOpencodeBusEvent(
    '{"id":"evt_2","type":"message.part.updated","properties":{"sessionID":"ses_1","part":{"id":"prt_1","type":"text","text":"你好世界"},"time":2}}',
    lens,
  );
  assert.deepEqual(second, { kind: "text_delta", arg: "世界" });
  assert.equal(lens.get("prt_1"), 4);
});

test("opencode 总线事件：ReasoningPart → thinking；ToolPart 首见报 tool_call 后去重", () => {
  const lens = new Map<string, number>();
  const think = parseOpencodeBusEvent(
    '{"id":"evt_1","type":"message.part.updated","properties":{"sessionID":"ses_1","part":{"id":"prt_r","type":"reasoning","text":"思考中"},"time":1}}',
    lens,
  );
  assert.deepEqual(think, { kind: "thinking", arg: "思考中" });
  const tool1 = parseOpencodeBusEvent(
    '{"id":"evt_2","type":"message.part.updated","properties":{"sessionID":"ses_1","part":{"id":"prt_t","type":"tool","callID":"c1","tool":"bash","state":{"status":"pending"}},"time":2}}',
    lens,
  );
  assert.deepEqual(tool1, { kind: "tool_call", arg: "bash" });
  const tool2 = parseOpencodeBusEvent(
    '{"id":"evt_3","type":"message.part.updated","properties":{"sessionID":"ses_1","part":{"id":"prt_t","type":"tool","callID":"c1","tool":"bash","state":{"status":"completed"}},"time":3}}',
    lens,
  );
  assert.equal(tool2, null);
});

test("opencode 总线事件：session.idle → done；其余事件/坏 JSON → null", () => {
  const lens = new Map<string, number>();
  assert.deepEqual(parseOpencodeBusEvent('{"id":"evt_1","type":"session.idle","properties":{"sessionID":"ses_1"}}', lens), {
    kind: "done",
  });
  assert.equal(parseOpencodeBusEvent('{"id":"evt_2","type":"message.updated","properties":{}}', lens), null);
  assert.equal(parseOpencodeBusEvent("not json", lens), null);
  assert.equal(parseOpencodeBusEvent("", lens), null);
});

test("opencode SSE data 前缀剥离：data 行取载荷，其余行返 null", () => {
  assert.equal(stripSseData('data: {"type":"session.idle"}'), '{"type":"session.idle"}');
  assert.equal(stripSseData("event: message"), null);
  assert.equal(stripSseData(": comment"), null);
  assert.equal(stripSseData("data:"), null);
});

test("opencode listen 端口解析 + prompt_async 请求体契约（parts 数组）", () => {
  assert.equal(parseOpencodeListenPort("opencode server listening on http://127.0.0.1:4567"), 4567);
  assert.equal(parseOpencodeListenPort("some other output"), null);
  const body = JSON.parse(buildOpencodePromptBody("你好")) as { parts: Array<{ type: string; text: string }> };
  assert.equal(body.parts[0]!.type, "text");
  assert.equal(body.parts[0]!.text, "你好");
});

test("会话事件 kind 名单：八形态齐备（契约生成源，批 3 含 permission_request）", () => {
  assert.deepEqual([...SESSION_EVENT_KINDS], [
    "session_init",
    "text_delta",
    "thinking",
    "tool_call",
    "permission_request",
    "done",
    "failed",
    "cancelled",
  ]);
});

test("ACP 会话事件解析：message_chunk→text_delta；thought_chunk→thinking；tool_call 显形", () => {
  assert.deepEqual(
    parseAcpSessionUpdate({ update: { sessionUpdate: "agent_message_chunk", content: { text: "你好" } } }),
    { kind: "text_delta", arg: "你好" },
  );
  assert.deepEqual(
    parseAcpSessionUpdate({ update: { sessionUpdate: "agent_thought_chunk", content: { text: "想想" } } }),
    { kind: "thinking", arg: "想想" },
  );
  assert.deepEqual(
    parseAcpSessionUpdate({ update: { sessionUpdate: "tool_call", title: "bash" } }),
    { kind: "tool_call", arg: "bash" },
  );
  assert.equal(parseAcpSessionUpdate({ update: { sessionUpdate: "plan" } }), null);
  assert.equal(parseAcpSessionUpdate({}), null);
});

test("ACP 权限请求事件构造：requestId + options 透传；缺 title 回落 toolCallId", () => {
  const ev = buildPermissionRequestEvent("perm-1", {
    toolCall: { title: "bash" },
    options: [{ optionId: "allow-once", kind: "allow_once", name: "Allow once" }],
  });
  assert.equal(ev.kind, "permission_request");
  assert.equal(ev.arg, "bash");
  assert.equal(ev.requestId, "perm-1");
  assert.equal(ev.options?.[0]?.optionId, "allow-once");
  const fallback = buildPermissionRequestEvent("perm-2", { toolCall: { toolCallId: "tc-9" }, options: [] });
  assert.equal(fallback.arg, "tc-9");
});
