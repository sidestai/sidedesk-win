import assert from "node:assert/strict";
import { test } from "node:test";
import { buildState, classifyTask } from "../src/router/classifier.ts";
import {
  createOpenJevAdapter,
  openJevFromEnv,
  parseOpenJevResponse,
  shannonConfidence,
} from "../src/router/openjev.ts";

test("OpenJev 契约：POST /v1/systemone + choice 题（state/questions/options）", async () => {
  let captured: { url: string; body: Record<string, unknown>; auth?: string } | null = null;
  const adapter = createOpenJevAdapter({
    endpoint: "http://127.0.0.1:8080/",
    apiKey: "sk-openjev",
    fetchImpl: (async (url: string, init: RequestInit) => {
      captured = {
        url,
        body: JSON.parse(init.body as string) as Record<string, unknown>,
        auth: (init.headers as Record<string, string>)["Authorization"],
      };
      return new Response(JSON.stringify({ answers: [{ id: "route", choice: "agent", confidence: 0.88 }] }));
    }) as unknown as typeof fetch,
  });

  const out = await adapter.decide(buildState("修复登录", ["claude"]), "该谁处理？", ["chat", "agent"]);
  assert.deepEqual(out, { label: "agent", confidence: 0.88 });
  assert.equal(captured!.url, "http://127.0.0.1:8080/v1/systemone");
  assert.equal(captured!.auth, "Bearer sk-openjev");
  const q = (captured!.body["questions"] as Array<Record<string, unknown>>)[0]!;
  assert.equal(q["type"], "choice");
  assert.deepEqual(q["options"], [{ label: "chat" }, { label: "agent" }]);
});

test("响应防御式解析：choice/label/option 与 confidence/probability 各实现兼容", () => {
  assert.deepEqual(parseOpenJevResponse({ answers: [{ choice: "chat", confidence: 0.7 }] }, "chat"), { label: "chat", confidence: 0.7 });
  assert.deepEqual(parseOpenJevResponse({ answers: [{ label: "agent", probability: 0.9 }] }, "chat"), { label: "agent", confidence: 0.9 });
  assert.deepEqual(parseOpenJevResponse({ answers: [{ option: "chat" }] }, "agent"), { label: "chat", confidence: 1 });
  // 无显式置信度但有概率分布 → 香农折算（注意：置信度 ≠ 该选项概率，而是 1−H(p)/lnK）
  const withDist = parseOpenJevResponse({ answers: [{ choice: "agent", probabilities: [0.05, 0.95] }] }, "chat");
  assert.equal(withDist?.label, "agent");
  assert.ok((withDist?.confidence ?? 0) >= 0.6, "决定性分布应过链上阈值 0.6");
  assert.ok((withDist?.confidence ?? 1) < 0.95, "熵口径下 0.95 概率不等于 0.95 置信（应为 ~0.71）");
  // 不合约
  assert.equal(parseOpenJevResponse({ answers: [] }, "chat"), null);
  assert.equal(parseOpenJevResponse({ other: 1 }, "chat"), null);
  assert.equal(parseOpenJevResponse("str", "chat"), null);
});

test("香农置信度：one-hot→1、均匀→0、可用 1−H(p)/lnK 口径", () => {
  assert.equal(shannonConfidence([1, 0]), 1);
  assert.equal(Math.round(shannonConfidence([0.5, 0.5]) * 100) / 100, 0);
  const mid = shannonConfidence([0.8, 0.2]);
  assert.ok(mid > 0 && mid < 1, `0.8/0.2 应居中，实得 ${mid}`);
  assert.equal(shannonConfidence([0, 0]), 0);
});

test("env 装配：未配置端点返回 null；配置后启用", () => {
  assert.equal(openJevFromEnv({} as NodeJS.ProcessEnv), null);
  assert.equal(openJevFromEnv({ OPENJEV_ENDPOINT: "  " } as NodeJS.ProcessEnv), null);
  assert.notEqual(openJevFromEnv({ OPENJEV_ENDPOINT: "http://127.0.0.1:8080" } as NodeJS.ProcessEnv), null);
});

test("四级链：OpenJev 命中优先于 LLM；低置信降级 LLM；缺省则跳过该级", async () => {
  const llmStub = (async () =>
    new Response(JSON.stringify({ choices: [{ message: { content: "CHAT" } }] }))) as typeof fetch;

  // OpenJev 高置信 → 直接采用
  const hit = await classifyTask(
    { text: "任务 修复登录bug", installedIds: ["claude"] },
    { openjev: { decide: async () => ({ label: "agent", confidence: 0.9 }) }, chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl: llmStub },
  );
  assert.equal(hit.source, "openjev");
  assert.equal(hit.mode, "agent");

  // OpenJev 低置信 → LLM
  const low = await classifyTask(
    { text: "任务 修复登录bug", installedIds: ["claude"] },
    { openjev: { decide: async () => ({ label: "chat", confidence: 0.3 }) }, chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl: llmStub },
  );
  assert.equal(low.source, "llm");
  assert.equal(low.mode, "chat");

  // 未配置 OpenJev（null）→ 直接 LLM
  const none = await classifyTask(
    { text: "任务 修复登录bug", installedIds: ["claude"] },
    { openjev: null, chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl: llmStub },
  );
  assert.equal(none.source, "llm");
});

test("四级链：JEV 优先于 OpenJev（官方在时报 JEV）", async () => {
  const r = await classifyTask(
    { text: "任务 修复登录bug", installedIds: ["claude"] },
    {
      jev: { decide: async () => ({ label: "chat", confidence: 0.95 }) },
      openjev: { decide: async () => ({ label: "agent", confidence: 0.95 }) },
    },
  );
  assert.equal(r.source, "jev");
  assert.equal(r.mode, "chat");
});
