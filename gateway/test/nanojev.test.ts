import assert from "node:assert/strict";
import { test } from "node:test";
import { buildState, classifyTask } from "../src/router/classifier.ts";
import { createNanoJev, extractRequest, scoreSignals } from "../src/router/nanojev.ts";

const nano = createNanoJev();

test("NanoJev：动作词/文件对象 → agent 且高置信", async () => {
  const state = buildState("修复登录bug，改一下 auth.ts", ["claude"]);
  const out = await nano.decide(state, "q", ["chat", "agent"]);
  assert.equal(out?.label, "agent");
  assert.ok(out!.confidence >= 0.6, `confidence=${out!.confidence}`);
});

test("NanoJev：疑问/解释类 → chat 且高置信", async () => {
  for (const t of ["什么是 RAG？", "解释一下记忆存储的原理", "为什么日志里没有输出"]) {
    const out = await nano.decide(buildState(t, ["claude"]), "q", ["chat", "agent"]);
    assert.equal(out?.label, "chat", t);
    assert.ok(out!.confidence >= 0.6, `${t} → ${out!.confidence}`);
  }
});

test("NanoJev：无信号 → 低置信（必定降级给下一级）", async () => {
  const out = await nano.decide(buildState("嗯", ["claude"]), "q", ["chat", "agent"]);
  assert.equal(out!.confidence, 0.3);
});

test("NanoJev：双侧信号冲突 → 分差小则低置信", async () => {
  const { agent, chat } = scoreSignals("这段代码为什么要这样写？");
  assert.ok(agent > 0 && chat > 0, "应同时命中两侧");
  const out = await nano.decide(buildState("这段代码为什么要这样写？", []), "q", ["chat", "agent"]);
  // 疑问权重(3+2) 高于代码名词(1.5)：判 chat，但置信度应低于纯信号场景
  assert.equal(out?.label, "chat");
  assert.ok(out!.confidence < 0.95);
});

test("extractRequest：从 state 串取回请求正文", () => {
  assert.equal(extractRequest("可用执行代理: claude\n用户请求: 修复bug"), "修复bug");
  assert.equal(extractRequest("没有标记的串"), "没有标记的串");
});

test("四级链：默认走 NanoJev（无需密钥、零成本）", async () => {
  const r1 = await classifyTask({ text: "任务 修复登录bug", installedIds: ["claude"] }, {});
  assert.equal(r1.source, "nanojev");
  assert.equal(r1.mode, "agent");

  const r2 = await classifyTask({ text: "任务 什么是 RAG？", installedIds: ["claude"] }, {});
  assert.equal(r2.source, "nanojev");
  assert.equal(r2.mode, "chat");
});

test("四级链：JEV 门控——未注入 jev 时不会走 jev 级；注入且高置信时优先", async () => {
  const noJev = await classifyTask({ text: "任务 修复bug", installedIds: ["claude"] }, { jev: null });
  assert.equal(noJev.source, "nanojev");

  const withJev = await classifyTask(
    { text: "任务 修复bug", installedIds: ["claude"] },
    { jev: { decide: async () => ({ label: "chat", confidence: 0.9 }) } },
  );
  assert.equal(withJev.source, "jev");
  assert.equal(withJev.mode, "chat"); // JEV 优先于 NanoJev
});

test("四级链：NanoJev 低置信 → 交给 LLM；LLM 失败 → 正则", async () => {
  const llmOk = await classifyTask(
    { text: "任务 嗯", installedIds: ["claude"] },
    {
      chat: { provider: "deepseek", apiKey: "sk-x" },
      fetchImpl: (async () => new Response(JSON.stringify({ choices: [{ message: { content: "CHAT" } }] }))) as typeof fetch,
    },
  );
  assert.equal(llmOk.source, "llm");
  assert.equal(llmOk.mode, "chat");

  const llmFail = await classifyTask(
    { text: "任务 嗯", installedIds: ["claude"] },
    { chat: { provider: "deepseek", apiKey: "sk-x" }, fetchImpl: (async () => { throw new Error("net"); }) as typeof fetch },
  );
  assert.equal(llmFail.source, "regex");
});
