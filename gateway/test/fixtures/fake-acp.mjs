// 假 ACP 服务器（#175 测试夹具）：按 argv[2] 场景模拟 agent 行为。
// 场景：ok（全流程含权限往返）/ perm（只测权限）/ unknown-request（未知请求）/ no-permission-options（空选项）。
// 应答结果经 agent_message_chunk 回显到 finalText（格式 "@answer {...}"），供测试断言。
// 注意：本夹具路径不得含空格——runAcp 对 ch.args 按 " " 切分。
import { createInterface } from "node:readline";

const mode = process.argv[2] ?? "ok";

const permOptions = [
  { optionId: "allow-once", name: "Allow once", kind: "allow_once" },
  { optionId: "reject-once", name: "Reject", kind: "reject_once" },
];

const send = (obj) => process.stdout.write(JSON.stringify(obj) + "\n");
const respond = (id, result) => send({ jsonrpc: "2.0", id, result });
const notifyUpdate = (update) => send({ jsonrpc: "2.0", method: "session/update", params: { sessionId: "fake-session", update } });

let promptId; // session/prompt 的客户端 id——回合结算要回给同一个 id

const rl = createInterface({ input: process.stdin, terminal: false });
rl.on("line", (line) => {
  if (line.trim().length === 0) return;
  let msg;
  try { msg = JSON.parse(line); } catch { return; }

  if (msg.method === "initialize") {
    respond(msg.id, { protocolVersion: 1, agentInfo: { name: "fake-acp", version: "0.0.1" }, authMethods: [] });
    return;
  }
  if (msg.method === "session/new") {
    respond(msg.id, { sessionId: "fake-session" });
    return;
  }
  if (msg.method === "session/prompt") {
    if (mode === "silent") return; // 永不结算——abort 测试的确定性挂起点
    promptId = msg.id;
    // 回显 prompt 形态（ContentBlock[] vs 裸字符串），供测试断言 promptBlocks 生效
    notifyUpdate({ sessionUpdate: "agent_message_chunk", content: { type: "text", text: `@prompt-form:${Array.isArray(msg.params?.prompt) ? "array" : "string"} ` } });

    if (mode === "ok") {
      notifyUpdate({ sessionUpdate: "agent_thought_chunk", content: { type: "text", text: "思考中" } });
      notifyUpdate({ sessionUpdate: "agent_message_chunk", content: { type: "text", text: "你好，" } });
      notifyUpdate({ sessionUpdate: "agent_message_chunk", content: { type: "text", text: "世界" } });
      notifyUpdate({ sessionUpdate: "tool_call", toolCallId: "t1", title: "read_file", kind: "other", status: "in_progress", rawInput: { cmd: "cat a.txt" } });
    }
    if (mode === "unknown-request") {
      // 未知 server→client 请求：应答必须是 -32601 错误帧，且回合不得挂死
      send({ jsonrpc: "2.0", id: 9001, method: "session/unsupported_thing", params: {} });
      return;
    }
    const options = mode === "no-permission-options" ? [] : permOptions;
    send({ jsonrpc: "2.0", id: 7001, method: "session/request_permission", params: { sessionId: "fake-session", toolCall: { toolCallId: "t1" }, options } });
    return;
  }

  // 权限应答（id 7001）或未知请求应答（id 9001）到达：回显后结算 prompt
  if (msg.id === 7001 || msg.id === 9001) {
    const echo = JSON.stringify(msg.result ?? msg.error);
    notifyUpdate({ sessionUpdate: "agent_message_chunk", content: { type: "text", text: `@answer ${echo}` } });
    if (promptId !== undefined) respond(promptId, { stopReason: "end_turn" });
    return;
  }
});

// stdin EOF（宿主 finish 会 end stdin）或 30s 空闲自撤，防孤儿进程
rl.on("close", () => process.exit(0));
setTimeout(() => process.exit(0), 30_000).unref();
