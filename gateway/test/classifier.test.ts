import assert from "node:assert/strict";
import { test } from "node:test";
import { buildState, classifyTask, parseLlmMode, type JevAdapter } from "../src/router/classifier.ts";
import { createJevAdapter, jevFromEnv, parseJevResponse } from "../src/router/jev.ts";

const input = (text: string) => ({ text, installedIds: ["claude", "qoder"] });

test("① Jev 高置信 → 直接采用，不触发后续级", async () => {
  let llmCalled = false;
  const jev: JevAdapter = { decide: async () => ({ label: "agent", confidence: 0.93 }) };
  const r = await classifyTask(input("任务 把这模块整理一下"), {
    jev,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () => {
      llmCalled = true;
      return new Response("{}");
    }) as typeof fetch,
  });
  assert.equal(r.mode, "agent");
  assert.equal(r.source, "jev");
  assert.equal(r.confidence, 0.93);
  assert.equal(llmCalled, false, "Jev 命中后不应调用 LLM");
});

test("② Jev 低置信 → 降级（关 NanoJev 以单测 LLM 级）", async () => {
  const jev: JevAdapter = { decide: async () => ({ label: "chat", confidence: 0.4 }) };
  const r = await classifyTask(input("任务 记忆存储用什么方案"), {
    jev,
    nanojev: null,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () =>
      new Response(JSON.stringify({ choices: [{ message: { content: "CHAT" } }] }))) as typeof fetch,
  });
  assert.equal(r.mode, "chat");
  assert.equal(r.source, "llm");
});

test("② Jev 抛错 → 降级（关 NanoJev 以单测 LLM 级）", async () => {
  const jev: JevAdapter = { decide: async () => { throw new Error("connection refused"); } };
  const r = await classifyTask(input("任务 修复bug"), {
    jev,
    nanojev: null,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () =>
      new Response(JSON.stringify({ choices: [{ message: { content: "AGENT" } }] }))) as typeof fetch,
  });
  assert.equal(r.mode, "agent");
  assert.equal(r.source, "llm");
});

test("③ LLM 不可用（无密钥/HTTP 失败）→ 正则兜底", async () => {
  const r1 = await classifyTask(input("任务 修复bug"), { jev: null, nanojev: null, chat: null });
  assert.equal(r1.mode, "agent");
  assert.equal(r1.source, "regex");

  const r2 = await classifyTask(input("任务 记忆存储用什么方案"), {
    jev: null,
    nanojev: null,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () => new Response("err", { status: 500 })) as typeof fetch,
  });
  assert.equal(r2.mode, "chat");
  assert.equal(r2.source, "regex");
});

test("LLM 输出解析：容错形态", () => {
  assert.equal(parseLlmMode("AGENT"), "agent");
  assert.equal(parseLlmMode(" chat。"), "chat");
  assert.equal(parseLlmMode("分类：AGENT"), "agent");
  assert.equal(parseLlmMode("既不是也不是"), null);
  assert.equal(parseLlmMode(""), null);
  assert.equal(parseLlmMode(null), null);
});

test("Jev state 含可用代理清单", () => {
  const s = buildState("修复登录", ["claude"]);
  assert.ok(s.includes("claude"));
  assert.ok(s.includes("修复登录"));
});

test("Jev 适配器：请求形态与响应防御式解析", async () => {
  let captured: { url: string; body: Record<string, unknown> } | null = null;
  const adapter = createJevAdapter({
    endpoint: "http://127.0.0.1:4319/",
    fetchImpl: (async (url: string, init: RequestInit) => {
      captured = { url, body: JSON.parse(init.body as string) as Record<string, unknown> };
      return new Response(JSON.stringify({ choice: "chat", probability: 0.77 }));
    }) as unknown as typeof fetch,
  });
  const out = await adapter.decide("state-x", "问题", ["chat", "agent"]);
  assert.deepEqual(out, { label: "chat", confidence: 0.77 });
  assert.equal(captured!.url, "http://127.0.0.1:4319/decide");
  assert.deepEqual(captured!.body["options"], ["chat", "agent"]);
});

test("Jev 响应解析：字段名兼容与置信度钳制", () => {
  assert.deepEqual(parseJevResponse({ label: "agent", confidence: 1.4 }), { label: "agent", confidence: 1 });
  assert.deepEqual(parseJevResponse({ answer: "chat" }), { label: "chat", confidence: 1 });
  assert.deepEqual(parseJevResponse({ choice: "agent", score: -0.2 }), { label: "agent", confidence: 0 });
  assert.equal(parseJevResponse({ foo: 1 }), null);
  assert.equal(parseJevResponse("str"), null);
});

test("Jev env 装配：未配置返回 null", () => {
  assert.equal(jevFromEnv({} as NodeJS.ProcessEnv), null);
  assert.equal(jevFromEnv({ JEV_ENDPOINT: "  " } as NodeJS.ProcessEnv), null);
  assert.notEqual(jevFromEnv({ JEV_ENDPOINT: "http://127.0.0.1:4319" } as NodeJS.ProcessEnv), null);
});
