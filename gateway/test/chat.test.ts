import assert from "node:assert/strict";
import { test } from "node:test";
import { parseChatSseLine, shouldEmitChunk } from "../src/chat/chat.ts";
import { CHAT_PROVIDERS, resolveProvider } from "../src/chat/providers.ts";
import { runChat } from "../src/chat/chat.ts";
import { classify } from "../src/router.ts";

test("SSE 帧解析：增量文本 / [DONE] / 非内容帧 / 噪声", () => {
  assert.equal(parseChatSseLine('data: {"choices":[{"delta":{"content":"你好"}}]}'), "你好");
  assert.equal(parseChatSseLine("data: [DONE]"), null);
  assert.equal(parseChatSseLine(""), null);
  assert.equal(parseChatSseLine(": keep-alive"), null);
  assert.equal(parseChatSseLine('data: {"choices":[{"delta":{}}]}'), null);
  assert.equal(parseChatSseLine('data: {"choices":[{"delta":{"role":"assistant"}}]}'), null);
  assert.equal(parseChatSseLine("data: not-json"), null);
});

test("增量节流：阈值或句末标点才上报", () => {
  assert.equal(shouldEmitChunk("短"), false);
  assert.equal(shouldEmitChunk("结束。"), true);
  assert.equal(shouldEmitChunk("换行\n"), true);
  assert.equal(shouldEmitChunk("x".repeat(60)), true);
});

test("提供商表：deepseek 默认 deepseek-flash（V4.1-Flash 现行 ID）", () => {
  assert.equal(resolveProvider("deepseek")?.defaultModel, "deepseek-flash");
  assert.ok(CHAT_PROVIDERS["deepseek"]?.baseUrl.startsWith("https://api.deepseek.com"));
  assert.equal(resolveProvider("no-such-provider"), null);
});

test("任务分类：点名/动作词 → agent；问句/闲聊 → chat", () => {
  const installed = ["claude", "qoder"];
  // 点名
  assert.equal(classify("任务 让claude看看这个bug", installed), "agent");
  assert.equal(classify("任务 用qoder重构", installed), "agent");
  // 动作词
  assert.equal(classify("任务 修复登录bug", installed), "agent");
  assert.equal(classify("任务 实现一个导出功能", installed), "agent");
  assert.equal(classify("任务 把这个模块重构一下", installed), "agent");
  // 问句/闲聊（带前缀=强制路由）→ chat
  assert.equal(classify("任务 记忆存储用什么方案", installed), "chat");
  assert.equal(classify("任务 解释一下什么是 RAG", installed), "chat");
  // #80 三分类：无前缀非动作 → PASTE（正则级保守；问句可被 LLM 层纠正为 CHAT）
  assert.equal(classify("今天天气如何", installed), "paste");
  assert.equal(classify("帮我在桌面创建一个文件", installed), "agent", "创建类动作词应命中 agent");
  // 未安装的 agent 点名不触发 agent 路径（回落到动作词/chat 判定）
  assert.equal(classify("任务 用gemini查一下资料", ["claude"]), "chat");
});

test("自定义模型（#71）：未知 provider 但带 baseUrl+model 时放行", async () => {
  let capturedUrl = "";
  let capturedBody: Record<string, unknown> = {};
  const originalFetch = globalThis.fetch;
  globalThis.fetch = (async (url: string, init: RequestInit) => {
    capturedUrl = url;
    capturedBody = JSON.parse(init.body as string) as Record<string, unknown>;
    // 返回一个最小 SSE 流（结束帧）
    const body = new ReadableStream({
      start(c) {
        const enc = new TextEncoder();
        c.enqueue(enc.encode('data: {"choices":[{"delta":{"content":"ok"}}]}\n\n'));
        c.enqueue(enc.encode("data: [DONE]\n\n"));
        c.close();
      },
    });
    return new Response(body, { status: 200 });
  }) as unknown as typeof fetch;
  try {
    const events: string[] = [];
    const r = await runChat(
      { provider: "custom-abc123", apiKey: "sk-x", baseUrl: "https://my.endpoint/v1", model: "my-model" },
      "你好",
      (ev) => events.push(ev.kind),
    );
    assert.equal(r.ok, true);
    assert.equal(r.result, "ok");
    assert.equal(capturedUrl, "https://my.endpoint/v1/chat/completions");
    assert.equal(capturedBody["model"], "my-model");
    assert.equal(capturedBody["reasoning_effort"], "none"); // 场景档：chat 关思考
    assert.ok(events.includes("started") && events.includes("done"));
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("自定义模型：未知 provider 且无 baseUrl/model → 明确失败", async () => {
  const events: string[] = [];
  const r = await runChat({ provider: "custom-nope", apiKey: "sk-x" }, "你好", (ev) => events.push(ev.kind));
  assert.equal(r.ok, false);
});
