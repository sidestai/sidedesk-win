import assert from "node:assert/strict";
import { test } from "node:test";
import { parseChatSseLine, shouldEmitChunk } from "../src/chat/chat.ts";
import { CHAT_PROVIDERS, resolveProvider } from "../src/chat/providers.ts";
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
  // 问句/闲聊 → chat
  assert.equal(classify("任务 记忆存储用什么方案", installed), "chat");
  assert.equal(classify("任务 解释一下什么是 RAG", installed), "chat");
  assert.equal(classify("今天天气如何", installed), "chat");
  // 未安装的 agent 点名不触发 agent 路径（回落到动作词/chat 判定）
  assert.equal(classify("任务 用gemini查一下资料", ["claude"]), "chat");
});
