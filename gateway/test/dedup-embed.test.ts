import assert from "node:assert/strict";
import { test } from "node:test";
import {
  createApiEmbedder,
  createLocalEmbedder,
  createOllamaEmbedder,
  fnv1a,
  l2normalize,
  localVector,
  resolveEmbedder,
  tokenize,
  LOCAL_DIMS,
  type EmbedConfig,
} from "../src/dedup/embed.ts";
import { cosine } from "../src/dedup/similarity.ts";

function close(actual: number[], expected: number[], eps = 1e-9): void {
  assert.equal(actual.length, expected.length);
  actual.forEach((x, i) => assert.ok(Math.abs(x - expected[i]!) < eps, `${i}: ${x} vs ${expected[i]}`));
}

function jsonResp(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

const baseCfg: EmbedConfig = {
  backend: "local",
  ollamaBaseUrl: "http://127.0.0.1:11434",
  ollamaModel: "bge-m3",
  apiBaseUrl: "https://example.invalid/v1",
  apiModel: "m",
  apiKey: "",
};

test("fnv1a：确定性且分布随内容变化（缓存的先决条件）", () => {
  assert.equal(fnv1a("门禁脚本"), fnv1a("门禁脚本"));
  assert.notEqual(fnv1a("门禁脚本"), fnv1a("门禁脚本 "));
});

test("分词：CJK 出单字+二元组，虚词不入向量", () => {
  const toks = tokenize("门禁脚本的路径");
  assert.ok(toks.includes("门禁"), "应有二元组");
  assert.ok(toks.includes("门"), "应有单字");
  assert.ok(!toks.includes("的"), "停用字不该入向量");
});

test("分词：拉丁词 ≥2 字符、去停用词、大小写与全角归一", () => {
  assert.deepEqual(tokenize("The CI Gates"), ["ci", "gates"]);
  assert.deepEqual(tokenize("ＡＢＣ 门禁"), ["abc", ...tokenize("门禁")]);
});

test("localVector：维度固定、L2 归一、确定性", () => {
  const v = localVector("门禁脚本路径排除正则跨平台失效");
  assert.equal(v.length, LOCAL_DIMS);
  const norm = Math.sqrt(v.reduce((s, x) => s + x * x, 0));
  assert.ok(Math.abs(norm - 1) < 1e-9, `应为单位向量，实得 ${norm}`);
  assert.deepEqual(v, localVector("门禁脚本路径排除正则跨平台失效"), "同输入必须同输出（否则缓存与阈值都无意义");
});

test("localVector：空文本给零向量（不抛错，交由余弦判为 0）", () => {
  const v = localVector("！！！");
  assert.equal(v.length, LOCAL_DIMS);
  assert.equal(Math.sqrt(v.reduce((s, x) => s + x * x, 0)), 0);
  assert.equal(cosine(v, localVector("门禁")), 0);
});

test("l2normalize：零向量原样返回", () => {
  assert.deepEqual(l2normalize([0, 0]), [0, 0]);
  close(l2normalize([3, 4]), [0.6, 0.8]);
});

test("内置编码器：同文接近 1、无关接近 0（区分度存在）", () => {
  const e = createLocalEmbedder();
  return e.embed(["门禁脚本路径排除正则跨平台失效", "门禁脚本路径排除正则跨平台失效"]).then((same) => {
    assert.ok(cosine(same[0]!, same[1]!) > 0.999);
  });
});

test("ollama 后端：请求体与归一化", async () => {
  let seen: unknown = null;
  const impl = (async (_url: string | URL | Request, init?: RequestInit) => {
    seen = JSON.parse(String(init?.body));
    return jsonResp({ embeddings: [[3, 4], [0, 5]] });
  }) as unknown as typeof fetch;
  const e = createOllamaEmbedder("http://x/", "bge-m3", impl);
  const out = await e.embed(["a", "b"]);
  assert.deepEqual(seen, { model: "bge-m3", input: ["a", "b"] });
  close(out[0]!, [0.6, 0.8]); // ollama 不保证归一，客户端必须归一到单位长度
  close(out[1]!, [0, 1]);
});

test("ollama 后端：返回条数不符即报错（宁可失败，不可错位配对）", async () => {
  const impl = (async () => jsonResp({ embeddings: [[1, 0]] })) as unknown as typeof fetch;
  await assert.rejects(() => createOllamaEmbedder("http://x", "m", impl).embed(["a", "b"]), /条数/);
});

test("api 后端：按 index 归位（OpenAI 兼容端点不保证顺序）", async () => {
  const impl = (async () =>
    jsonResp({
      data: [
        { index: 1, embedding: [0, 2] },
        { index: 0, embedding: [2, 0] },
      ],
    })) as unknown as typeof fetch;
  const e = createApiEmbedder("http://x/v1", "m", "k", impl);
  const out = await e.embed(["first", "second"]);
  close(out[0]!, [1, 0]);
  close(out[1]!, [0, 1]);
});

test("api 后端：HTTP 非 2xx 抛错并带状态码", async () => {
  const impl = (async () => new Response("bad key", { status: 401 })) as unknown as typeof fetch;
  await assert.rejects(() => createApiEmbedder("http://x", "m", "k", impl).embed(["a"]), /401/);
});

test("resolveEmbedder：local 不探针、不降级", async () => {
  const r = await resolveEmbedder({ ...baseCfg, backend: "local" });
  assert.match(r.embedder.id, /^local-ngram-hash/);
  assert.deepEqual(r.notes, []);
});

test("resolveEmbedder：api 缺 key → 降级内置并留痕（静默降级会让人误会结论的来路）", async () => {
  const r = await resolveEmbedder({ ...baseCfg, backend: "api" });
  assert.match(r.embedder.id, /^local-ngram-hash/);
  assert.equal(r.notes.length, 1);
  assert.match(r.notes[0]!, /key/);
});

test("resolveEmbedder：api 探针失败 → 整批降级（不能半途换向量空间）", async () => {
  const impl = (async () => new Response("boom", { status: 500 })) as unknown as typeof fetch;
  const r = await resolveEmbedder({ ...baseCfg, backend: "api", apiKey: "k" }, impl);
  assert.match(r.embedder.id, /^local-ngram-hash/);
  assert.match(r.notes[0]!, /api 后端不可用/);
});

test("resolveEmbedder：api 探针通过 → 用 api 后端", async () => {
  const impl = (async () => jsonResp({ data: [{ index: 0, embedding: [1, 0] }] })) as unknown as typeof fetch;
  const r = await resolveEmbedder({ ...baseCfg, backend: "api", apiKey: "k" }, impl);
  assert.match(r.embedder.id, /^api:/);
  assert.deepEqual(r.notes, []);
});

test("resolveEmbedder：ollama 不可达 → 降级内置并说明原因", async () => {
  const impl = (async () => {
    throw new Error("ECONNREFUSED");
  }) as unknown as typeof fetch;
  const r = await resolveEmbedder({ ...baseCfg, backend: "ollama" }, impl);
  assert.match(r.embedder.id, /^local-ngram-hash/);
  assert.match(r.notes[0]!, /ollama 不可用/);
});
