import assert from "node:assert/strict";
import { test } from "node:test";
import { buildState, cacheClear, classifyTask, parseLlmMode, type JevAdapter } from "../src/router/classifier.ts";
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

test("② Jev 低置信 → 降级（关 OpenJev 以单测 LLM 级）", async () => {
  const jev: JevAdapter = { decide: async () => ({ label: "chat", confidence: 0.4 }) };
  const r = await classifyTask(input("任务 记忆存储用什么方案"), {
    jev,
    openjev: null,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () =>
      new Response(JSON.stringify({ choices: [{ message: { content: "CHAT" } }] }))) as typeof fetch,
  });
  assert.equal(r.mode, "chat");
  assert.equal(r.source, "llm");
});

test("② Jev 抛错 → 降级（关 OpenJev 以单测 LLM 级）", async () => {
  const jev: JevAdapter = { decide: async () => { throw new Error("connection refused"); } };
  const r = await classifyTask(input("任务 修复bug"), {
    jev,
    openjev: null,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () =>
      new Response(JSON.stringify({ choices: [{ message: { content: "AGENT" } }] }))) as typeof fetch,
  });
  assert.equal(r.mode, "agent");
  assert.equal(r.source, "llm");
});

test("③ LLM 不可用（无密钥/HTTP 失败）→ 正则兜底", async () => {
  cacheClear(); // 清分类缓存，确保走真实路径（缓存命中的语义由专门用例覆盖）
  const r1 = await classifyTask(input("任务 修复bug"), { jev: null, openjev: null, chat: null });
  assert.equal(r1.mode, "agent");
  assert.equal(r1.source, "regex");

  const r2 = await classifyTask(input("任务 记忆存储用什么方案"), {
    jev: null,
    openjev: null,
    chat: { provider: "deepseek", apiKey: "sk-x" },
    fetchImpl: (async () => new Response("err", { status: 500 })) as typeof fetch,
  });
  assert.equal(r2.mode, "chat");
  assert.equal(r2.source, "regex");
});

test("分类缓存：同文本第二次不再发起调用（0ms 复用）", async () => {
  cacheClear();
  let calls = 0;
  const fetchImpl = (async () => {
    calls++;
    return new Response(JSON.stringify({ choices: [{ message: { content: "AGENT" } }] }));
  }) as typeof fetch;
  const first = await classifyTask(
    { text: "任务 缓存测试文本", installedIds: ["claude"] },
    { openjev: null, chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl },
  );
  const second = await classifyTask(
    { text: "任务 缓存测试文本", installedIds: ["claude"] },
    { openjev: null, chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl },
  );
  assert.equal(first.mode, "agent");
  assert.equal(second.mode, "agent");
  assert.equal(calls, 1, "第二次应命中缓存，不发起调用");
  cacheClear();
});

test("LLM 超时：AbortSignal 触发 → 降级（不卡住 dispatch）", async () => {
  cacheClear();
  const slowFetch = (async (_url: string, init: RequestInit) => {
    // 模拟服务端挂起：只响应 abort
    return await new Promise<Response>((_resolve, reject) => {
      init.signal?.addEventListener("abort", () => reject(new Error("aborted")));
    });
  }) as unknown as typeof fetch;
  const t0 = Date.now();
  const r = await classifyTask(
    { text: "任务 超时测试", installedIds: ["claude"] },
    { openjev: null, chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl: slowFetch },
  );
  assert.equal(r.source, "regex"); // 降级兜底而非抛错
  assert.ok(Date.now() - t0 < 5000, "降级应在超时保护内完成（测试桩未真等 3s，断言不挂起即可）");
  cacheClear();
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

test("#80 三分类（auto）：LLM 判 PASTE → 原样粘贴", async () => {
  const r = await classifyTask(
    { text: "帮我把这段话发出去", installedIds: ["claude"] },
    {
      jev: null, openjev: null,
      chat: { provider: "deepseek", apiKey: "sk-x" },
      fetchImpl: (async () => new Response(JSON.stringify({ choices: [{ message: { content: "PASTE" } }] }))) as typeof fetch,
    },
  );
  assert.equal(r.mode, "paste");
  assert.equal(r.source, "llm");
});

test("#80 强制口令（任务前缀）：LLM 答 PASTE 不采纳 → 逐级下穿至正则", async () => {
  const r = await classifyTask(
    { text: "任务 今天天气如何", installedIds: ["claude"] },
    {
      jev: null, openjev: null,
      chat: { provider: "deepseek", apiKey: "sk-x" },
      fetchImpl: (async () => new Response(JSON.stringify({ choices: [{ message: { content: "PASTE" } }] }))) as typeof fetch,
    },
  );
  assert.equal(r.source, "regex", "前缀强制时 paste 应被守卫拦下，落到正则（forced→chat）");
  assert.equal(r.mode, "chat");
});

test("#80 parseLlmMode：PASTE 识别与冲突回退", () => {
  assert.equal(parseLlmMode("PASTE"), "paste");
  assert.equal(parseLlmMode(" 粘贴。"), "paste");
  assert.equal(parseLlmMode("AGENT"), "agent");
  assert.equal(parseLlmMode("CHAT"), "chat");
  assert.equal(parseLlmMode("PASTE CHAT 混杂"), null);
});
