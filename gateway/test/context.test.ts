import assert from "node:assert/strict";
import { test } from "node:test";
import { combine, FALLBACK_BUDGETS, normalize, SECTION_ORDER, truncateHeadTail, TRUNCATION_MARK } from "../src/context/registry.ts";
import { assembleContext, SECTION_SEPARATOR } from "../src/context/assembler.ts";

test("normalize：按固定段序排序（声明序无关）", () => {
  const out = normalize([
    { key: "task/user", content: "t" },
    { key: "core/base", content: "b" },
    { key: "memory/recall", content: "m" },
  ]);
  assert.deepEqual(out.map((s) => s.key), ["core/base", "memory/recall", "task/user"]);
});

test("normalize：未知键与重复键报错（opencode 契约）", () => {
  assert.throws(
    () => normalize([{ key: "task/user", content: "t" }, { key: "task/user", content: "t2" }]),
    /duplicate context section key/,
  );
  assert.throws(
    // @ts-expect-error 故意用非法键验证运行时校验
    () => normalize([{ key: "core/unknown", content: "x" }]),
    /unknown context section key/,
  );
});

test("truncateHeadTail：预算内原样；超限头 2/3 尾 1/3 中间标记", () => {
  assert.equal(truncateHeadTail("short", 100), "short");
  const text = "H".repeat(60) + "M".repeat(60) + "T".repeat(60);
  const out = truncateHeadTail(text, 100);
  assert.ok(out.length <= 100);
  assert.ok(out.includes(TRUNCATION_MARK));
  assert.ok(out.startsWith("H"));
  assert.ok(out.endsWith("T"));
  assert.ok(!out.includes("M".repeat(10)), "中段应被裁掉");
});

test("combine：空内容段剔除 + 逐段预算截断（dsh-memory-pyramid 固定阅读预算）", () => {
  const out = combine([
    { key: "memory/recall", content: "x".repeat(FALLBACK_BUDGETS["memory/recall"] + 500) },
    { key: "core/tools", content: "   " }, // 空白 → 剔除
  ]);
  assert.deepEqual(out.map((s) => s.key), ["memory/recall"]);
  assert.ok(out[0]!.content.length <= FALLBACK_BUDGETS["memory/recall"]);
  assert.ok(out[0]!.content.includes(TRUNCATION_MARK));
});

test("装配：固定七段顺序渲染，缺省段自动跳过（确定性）", () => {
  const { prompt, sections } = assembleContext({
    task: "修复登录bug",
    memory: "上次改动在 auth.ts",
    environment: { os: "win32", cwd: "C:\\repo", now: "2026-09-21T00:00:00Z" },
    tools: "cli(claude)",
  });
  assert.deepEqual(sections, ["core/base", "core/environment", "core/tools", "memory/recall", "task/user"]);
  // 顺序契约：Role 在最前、Task 在最后
  assert.ok(prompt.indexOf("## Role") < prompt.indexOf("## Environment"));
  assert.ok(prompt.indexOf("## Relevant Memory") < prompt.indexOf("## Task"));
  assert.ok(prompt.endsWith("修复登录bug"));
  assert.ok(prompt.includes(SECTION_SEPARATOR));
  // 确定性：同输入同输出
  const again = assembleContext({
    task: "修复登录bug",
    memory: "上次改动在 auth.ts",
    environment: { os: "win32", cwd: "C:\\repo", now: "2026-09-21T00:00:00Z" },
    tools: "cli(claude)",
  });
  assert.equal(prompt, again.prompt);
});

test("装配：技能目录段在工具段之后、记忆段之前（dsh 分层）", () => {
  const { sections } = assembleContext({ task: "t", skillCatalog: "commit: 提交规范", tools: "cli(claude)" });
  assert.deepEqual(sections, ["core/base", "core/environment", "core/tools", "skill/catalog", "task/user"]);
});

test("装配瀑布：extraSources 可覆写内置段（dsh system-prompt/assemble 干预点）", () => {
  const { prompt, sections } = assembleContext(
    { task: "t" },
    { extraSources: [{ key: "core/base", content: "OVERRIDDEN PERSONA" }] },
  );
  assert.ok(prompt.includes("OVERRIDDEN PERSONA"));
  assert.ok(!prompt.includes("SideDesk desktop assistant"), "内置 base 应被覆写");
  assert.deepEqual(sections, ["core/base", "core/environment", "task/user"]);
});

test("装配瀑布：extraSources 可追加合规的新段", () => {
  const { sections } = assembleContext(
    { task: "t" },
    { extraSources: [{ key: "project/materials", content: "docs/architecture.md 摘要" }] },
  );
  assert.deepEqual(sections, ["core/base", "core/environment", "project/materials", "task/user"]);
});

test("段序常量稳定性：SECTION_ORDER 即对外契约", () => {
  assert.deepEqual([...SECTION_ORDER], [
    "core/base",
    "core/environment",
    "core/tools",
    "skill/catalog",
    "memory/recall",
    "project/materials",
    "task/user",
  ]);
});
