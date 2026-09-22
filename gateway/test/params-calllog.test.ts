import assert from "node:assert/strict";
import { mkdtempSync, readFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { before, test } from "node:test";
import { profileFor, SCENE_PROFILES } from "../src/chat/params.ts";
import { parseUsageLine } from "../src/chat/chat.ts";
import { clearRecent, logDir, recentCalls, recordLlmCall } from "../src/observability/calllog.ts";
import { FALLBACK_BUDGETS } from "../src/context/registry.ts";

const dir = mkdtempSync(join(tmpdir(), "sd-calllog-"));
before(() => {
  process.env["SD_LOG_DIR"] = dir;
  clearRecent();
});

test("场景参数档：两场景均关思考；classify 确定性、chat 自然表达", () => {
  assert.equal(SCENE_PROFILES.classify.reasoning_effort, "none");
  assert.equal(SCENE_PROFILES.chat.reasoning_effort, "none"); // 用户定向：chat 类不开思考
  assert.equal(SCENE_PROFILES.classify.temperature, 0);
  assert.ok(SCENE_PROFILES.chat.temperature > 0 && SCENE_PROFILES.chat.temperature <= 1);
  assert.ok(SCENE_PROFILES.classify.max_tokens < SCENE_PROFILES.chat.max_tokens);
});

test("场景参数档：可按字段覆盖", () => {
  const p = profileFor("chat", { max_tokens: 128 });
  assert.equal(p.max_tokens, 128);
  assert.equal(p.reasoning_effort, "none"); // 未覆盖字段保持档位值
});

test("usage 帧解析：末帧带 usage / 无 usage / 噪声", () => {
  assert.deepEqual(parseUsageLine('data: {"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}'), {
    prompt_tokens: 10, completion_tokens: 5, total_tokens: 15,
  });
  assert.equal(parseUsageLine('data: {"choices":[{"delta":{"content":"x"}}]}'), undefined);
  assert.equal(parseUsageLine("data: [DONE]"), undefined);
  assert.equal(parseUsageLine("garbage"), undefined);
});

test("调用记录：环形缓冲 + JSONL 落盘（完整参数）", () => {
  const rec = recordLlmCall({
    scene: "chat", provider: "deepseek", model: "deepseek-flash",
    params: { temperature: 0.6, top_p: 0.95, max_tokens: 800, reasoning_effort: "none" },
    promptChars: 120, answerChars: 45, ms: 830, ok: true,
    usage: { prompt_tokens: 40, completion_tokens: 30, total_tokens: 70 },
  });
  assert.ok(rec.ts.length > 0);
  const recent = recentCalls(5);
  assert.equal(recent[0]!.model, "deepseek-flash");
  assert.equal(recent[0]!.params.reasoning_effort, "none");

  const lines = readFileSync(join(logDir(), "gateway-llm.jsonl"), "utf8").trim().split("\n");
  const last = JSON.parse(lines[lines.length - 1]!) as { scene: string; params: { max_tokens: number }; usage: { total_tokens: number } };
  assert.equal(last.scene, "chat");
  assert.equal(last.params.max_tokens, 800);
  assert.equal(last.usage.total_tokens, 70);
});

test("上下文预算已收紧（省 token）", () => {
  assert.ok(FALLBACK_BUDGETS["memory/recall"] <= 2000);
  assert.ok(FALLBACK_BUDGETS["project/materials"] <= 3000);
  assert.ok(FALLBACK_BUDGETS["task/user"] <= 2000);
  const total = Object.values(FALLBACK_BUDGETS).reduce((a, b) => a + b, 0);
  assert.ok(total <= 8000, `段预算总和 ${total} 应显著小于旧值(18200)`);
});
