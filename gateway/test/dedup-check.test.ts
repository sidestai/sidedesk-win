import assert from "node:assert/strict";
import { mkdirSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { BACKEND_THRESHOLDS, checkAgainstOpen, loadConfig, scanOpen } from "../src/dedup/check.ts";
import { clearResourceCache, resetResourcesDir } from "../src/config/resources.ts";

/**
 * 配置优先级与端到端编排。
 * 取数一律用假 fetch（测试不联网），后端固定 local（不触发探针的额外请求）。
 */

const tmp = mkdtempSync(join(tmpdir(), "sd-dedup-check-"));

function jsonResp(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function row(n: number, title: string, body = "", updated = "2026-10-10T00:00:00Z"): Record<string, unknown> {
  return { number: n, title, body, updated_at: updated, html_url: `u${n}`, labels: [] };
}

const envc: NodeJS.ProcessEnv = {};

test("loadConfig：默认 local 后端、阈值取该后端分档（阈值跨后端没有意义）", () => {
  const cfg = loadConfig({ cachePath: "" }, envc);
  assert.equal(cfg.backend, "local");
  assert.deepEqual(cfg.thresholds, BACKEND_THRESHOLDS.local);
  assert.equal(cfg.maxBodyChars, 300);
});

test("loadConfig：切后端即换阈值默认值（local 与语义档不同量级）", () => {
  const cfg = loadConfig({ backend: "api", cachePath: "" }, envc);
  assert.deepEqual(cfg.thresholds, BACKEND_THRESHOLDS.api);
  assert.notDeepEqual(BACKEND_THRESHOLDS.api, BACKEND_THRESHOLDS.local);
});

test("loadConfig：显式参数 > 环境变量 > tuning.json", () => {
  const dir = join(tmp, "res");
  mkdirSync(join(dir), { recursive: true });
  writeFileSync(
    join(dir, "tuning.json"),
    JSON.stringify({ dedup: { backend: "ollama", topK: 9, maxBodyChars: 111, duplicateThreshold: 0.9 } }),
    "utf8",
  );
  process.env["SD_RESOURCES_DIR"] = dir;
  resetResourcesDir();
  clearResourceCache();
  try {
    const fromTuning = loadConfig({ cachePath: "" }, envc);
    assert.equal(fromTuning.backend, "ollama", "tuning 覆盖内置默认");
    assert.equal(fromTuning.topK, 9);
    assert.equal(fromTuning.maxBodyChars, 111);
    assert.equal(fromTuning.thresholds.duplicate, 0.9, "tuning 里的阈值覆盖分档默认值");

    const fromEnv = loadConfig({ cachePath: "" }, { SD_DEDUP_BACKEND: "api" });
    assert.equal(fromEnv.backend, "api", "env 覆盖 tuning");

    const explicit = loadConfig({ backend: "local", topK: 2, cachePath: "" }, { SD_DEDUP_BACKEND: "api" });
    assert.equal(explicit.backend, "local", "显式参数覆盖 env");
    assert.equal(explicit.topK, 2);
  } finally {
    delete process.env["SD_RESOURCES_DIR"];
    resetResourcesDir();
    clearResourceCache();
  }
});

test("loadConfig：apiKey 只从显式参数/环境来，不从 tuning.json（它随包进版本库）", () => {
  const dir = join(tmp, "res2");
  mkdirSync(dir, { recursive: true });
  writeFileSync(join(dir, "tuning.json"), JSON.stringify({ dedup: { apiKey: "泄露的-key" } }), "utf8");
  process.env["SD_RESOURCES_DIR"] = dir;
  resetResourcesDir();
  clearResourceCache();
  try {
    assert.equal(loadConfig({ cachePath: "" }, envc).embed.apiKey, "", "tuning.json 里的 key 必须被忽略");
    assert.equal(loadConfig({ cachePath: "" }, { SD_DEDUP_API_KEY: "env-key" }).embed.apiKey, "env-key");
    assert.equal(loadConfig({ apiKey: "cli-key", cachePath: "" }, { SD_DEDUP_API_KEY: "env-key" }).embed.apiKey, "cli-key");
  } finally {
    delete process.env["SD_RESOURCES_DIR"];
    resetResourcesDir();
    clearResourceCache();
  }
});

test("checkAgainstOpen：新文本与语料比对，只出自宣的相似项，并带判据元信息", async () => {
  const impl = (async (url: string | URL | Request) => {
    const u = String(url);
    assert.match(u, /\/repos\/o\/r\/issues\?state=open/);
    return jsonResp([
      row(1, "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠，Linux 下被误扫", "反斜杠导致 Linux 上把构建产物扫进门禁"),
      row(2, "DeskClock 插件指针在深色主题下对比度不足"),
    ]);
  }) as unknown as typeof fetch;
  const cfg = loadConfig({ cachePath: "" }, envc);
  const r = await checkAgainstOpen(
    { title: "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠，Linux 下被误扫", body: "反斜杠导致 Linux 上把构建产物扫进门禁" },
    cfg,
    { repo: "o/r", token: "t", fetchImpl: impl, saveCache: false },
  );
  assert.equal(r.corpusSize, 2);
  assert.equal(r.matches[0]!.number, 1, "同文语料必须排第一");
  assert.equal(r.matches[0]!.verdict, "duplicate");
  assert.equal(r.matches.filter((m) => m.number === 2).length, 0, "无关项不该列出");
  assert.match(r.embedderId, /^local-ngram-hash/);
});

test("checkAgainstOpen：查已有 issue 时排除自身（否则永远拿满分自比）", async () => {
  const impl = (async () => jsonResp([row(7, "同一句话当作标题"), row(8, "无关的另一件事")])) as unknown as typeof fetch;
  const cfg = loadConfig({ cachePath: "" }, envc);
  const r = await checkAgainstOpen({ title: "", number: 7 }, cfg, { repo: "o/r", token: "t", fetchImpl: impl, saveCache: false });
  assert.equal(r.matches.filter((m) => m.number === 7).length, 0);
  assert.equal(r.corpusSize, 1, "自身从语料里剔除");
});

test("checkAgainstOpen：待查 issue 不在 open 列表时单独取（被关闭不等于无需检查）", async () => {
  const seen: string[] = [];
  const impl = (async (url: string | URL | Request) => {
    const u = String(url);
    seen.push(u);
    if (u.includes("/issues?")) return jsonResp([row(1, "仍然开着的另一件事")]);
    if (u.endsWith("/issues/42")) {
      return jsonResp(row(42, "已关闭但仍要查的这件事", "", "2026-10-09T00:00:00Z"));
    }
    return new Response("nf", { status: 404 });
  }) as unknown as typeof fetch;
  const cfg = loadConfig({ cachePath: "" }, envc);
  const r = await checkAgainstOpen({ title: "", number: 42 }, cfg, { repo: "o/r", token: "t", fetchImpl: impl, saveCache: false });
  assert.ok(seen.some((u) => u.endsWith("/issues/42")));
  assert.equal(r.corpusSize, 1);
});

test("scanOpen：把重复对聚成簇，返回 weakest", async () => {
  const impl = (async () =>
    jsonResp([
      row(1, "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠", "Linux 下 tests/bin/obj 被误扫"),
      row(2, "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠", "Linux 下 tests/bin/obj 被误扫"),
      row(3, "云盘同步冲突文件命名规则待定"),
    ])) as unknown as typeof fetch;
  const cfg = loadConfig({ cachePath: "" }, envc);
  const r = await scanOpen(cfg, { repo: "o/r", token: "t", fetchImpl: impl, saveCache: false });
  assert.equal(r.clusters.length, 1);
  assert.deepEqual(r.clusters[0]!.numbers, [1, 2]);
  assert.equal(r.corpusSize, 3);
});

test("后端不可用时整批降级并留痕（不半途换空间，也不静默）", async () => {
  const impl = (async (url: string | URL | Request) => {
    if (!String(url).includes("/issues?")) return new Response("boom", { status: 500 }); // api 探针必失败
    return jsonResp([row(1, "任意一条")]);
  }) as unknown as typeof fetch;
  const cfg = loadConfig({ backend: "api", apiKey: "k", cachePath: "" }, envc);
  const r = await checkAgainstOpen({ title: "待查" }, cfg, { repo: "o/r", token: "t", fetchImpl: impl, saveCache: false });
  assert.match(r.embedderId, /^local-ngram-hash/, "探针失败必须整批落到内置编码器");
  assert.equal(r.notes.length, 1);
});
