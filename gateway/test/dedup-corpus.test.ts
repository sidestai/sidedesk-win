import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import {
  composeIssueText,
  embedCorpus,
  fetchIssue,
  fetchOpenIssues,
  issueText,
  loadEmbedCache,
  saveEmbedCache,
  type EmbedCacheFile,
  type IssueDoc,
} from "../src/dedup/corpus.ts";
import { createLocalEmbedder, type Embedder } from "../src/dedup/embed.ts";

const tmp = mkdtempSync(join(tmpdir(), "sd-dedup-"));

function jsonResp(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function rawIssue(n: number, over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    number: n,
    title: `标题 ${n}`,
    body: `正文 ${n}`,
    updated_at: "2026-10-10T00:00:00Z",
    html_url: `https://example.invalid/${n}`,
    labels: [{ name: "bug" }],
    ...over,
  };
}

test("fetchOpenIssues：排除 PR（REST /issues 会把 PR 一并返回）", async () => {
  const impl = (async () =>
    jsonResp([rawIssue(1), rawIssue(2, { pull_request: { url: "x" } }), { number: "bad" }])) as unknown as typeof fetch;
  const docs = await fetchOpenIssues({ repo: "o/r", token: "t", fetchImpl: impl });
  assert.deepEqual(docs.map((d) => d.number), [1]);
  assert.deepEqual(docs[0]!.labels, ["bug"]);
  assert.equal(docs[0]!.url, "https://example.invalid/1");
});

test("fetchOpenIssues：满页继续翻页，非满页即停", async () => {
  const pages: number[] = [];
  const impl = (async (url: string | URL | Request) => {
    const page = Number(/[?&]page=(\d+)/.exec(String(url))?.[1] ?? "0");
    pages.push(page);
    return jsonResp(page === 1 ? Array.from({ length: 100 }, (_, i) => rawIssue(i + 1)) : [rawIssue(999)]);
  }) as unknown as typeof fetch;
  const docs = await fetchOpenIssues({ repo: "o/r", token: "t", fetchImpl: impl });
  assert.deepEqual(pages, [1, 2]);
  assert.equal(docs.length, 101);
});

test("fetchOpenIssues：HTTP 失败抛错并带状态码（不静默当空语料）", async () => {
  const impl = (async () => new Response("nope", { status: 403 })) as unknown as typeof fetch;
  await assert.rejects(() => fetchOpenIssues({ repo: "o/r", token: "t", fetchImpl: impl }), /403/);
});

test("fetchIssue：404 返回 null（已关闭/无权限时由调用方决定怎么退）", async () => {
  const impl = (async () => new Response("gone", { status: 404 })) as unknown as typeof fetch;
  assert.equal(await fetchIssue(1, { repo: "o/r", token: "t", fetchImpl: impl }), null);
});

test("composeIssueText：标题出现两次、正文按上限截断", () => {
  const text = composeIssueText("标题", "0123456789", 4);
  assert.equal(text, "标题\n标题\n0123");
  const doc: IssueDoc = { number: 1, title: "标题", body: "0123456789", updatedAt: "", labels: [], url: "" };
  assert.equal(issueText(doc, 4), text, "语料与待查文本必须走同一套组装");
});

/** 计数型假嵌入器：既能断言调用次数，也能断言批大小。 */
function countingEmbedder(maxBatch: number): Embedder & { calls: string[][] } {
  const calls: string[][] = [];
  return {
    id: `fake-d${maxBatch}`,
    maxBatch,
    calls,
    // 用文本长度当向量，只关心条数与顺序
    embed: (texts) => {
      calls.push([...texts]);
      return Promise.resolve(texts.map((t) => [t.length, 1]));
    },
  };
}

function doc(n: number, updatedAt = "t1"): IssueDoc {
  return { number: n, title: `标题 ${n}`, body: "正文", updatedAt, labels: [], url: "" };
}

test("embedCorpus：首次全 miss，二次全 hit（缓存按编号 + updatedAt 命中）", async () => {
  const cache = join(tmp, "c1.json");
  const e = countingEmbedder(10);
  const first = await embedCorpus([doc(1), doc(2)], e, { cachePath: cache, maxBodyChars: 100 });
  assert.equal(first.hits, 0);
  assert.equal(first.misses, 2);
  assert.equal(first.vectors.size, 2);
  const second = await embedCorpus([doc(1), doc(2)], e, { cachePath: cache, maxBodyChars: 100 });
  assert.equal(second.hits, 2);
  assert.equal(second.misses, 0);
  assert.equal(e.calls.length, 1, "命中缓存的条目不该再发嵌入请求");
});

test("embedCorpus：issue 被编辑（updatedAt 变）即重算——否则改过的标题一直带着旧向量参与比对", async () => {
  const cache = join(tmp, "c2.json");
  const e = countingEmbedder(10);
  await embedCorpus([doc(1, "t1")], e, { cachePath: cache, maxBodyChars: 100 });
  const r = await embedCorpus([doc(1, "t2")], e, { cachePath: cache, maxBodyChars: 100 });
  assert.equal(r.misses, 1);
  assert.equal(r.hits, 0);
});

test("embedCorpus：缓存按 maxBatch 分批（云端端点有条数上限）", async () => {
  const cache = join(tmp, "c3.json");
  const e = countingEmbedder(2);
  await embedCorpus([doc(1), doc(2), doc(3), doc(4), doc(5)], e, { cachePath: cache, maxBodyChars: 100 });
  assert.deepEqual(e.calls.map((c) => c.length), [2, 2, 1]);
});

test("embedCorpus：已消失的 issue 条目被清理（缓存只增不减会一直涨）", async () => {
  const cache = join(tmp, "c4.json");
  const e = countingEmbedder(10);
  await embedCorpus([doc(1), doc(2)], e, { cachePath: cache, maxBodyChars: 100 });
  await embedCorpus([doc(1)], e, { cachePath: cache, maxBodyChars: 100 });
  const saved = JSON.parse(readFileSync(cache, "utf8")) as EmbedCacheFile;
  assert.deepEqual(Object.keys(saved.entries), ["1"]);
});

test("缓存指纹不匹配即整份作废（跨向量空间比对会给出静默错误的相似度）", async () => {
  const cache = join(tmp, "c5.json");
  saveEmbedCache(cache, { fingerprint: "local-ngram-hash-v1-d512", entries: { "1": { updatedAt: "t1", vector: [1] } } });
  assert.equal(loadEmbedCache(cache, "api:other|m"), null);
  assert.notEqual(loadEmbedCache(cache, "local-ngram-hash-v1-d512"), null);
});

test("缓存文件损坏/缺失：当没有缓存（缓存是加速手段，不该成为失败来源）", () => {
  const broken = join(tmp, "c6.json");
  writeFileSync(broken, "{ 不是 json", "utf8");
  assert.equal(loadEmbedCache(broken, "x"), null);
  assert.equal(loadEmbedCache(join(tmp, "absent.json"), "x"), null);
  assert.equal(loadEmbedCache("", "x"), null, "空路径 = 禁用缓存");
});

test("embedCorpus：save=false 不落盘（测试与干跑不该污染缓存）", async () => {
  const cache = join(tmp, "c7.json");
  const e = countingEmbedder(10);
  await embedCorpus([doc(1)], e, { cachePath: cache, maxBodyChars: 100, save: false });
  assert.equal(loadEmbedCache(cache, e.id), null);
});

test("内置编码器可作语料后端：真实向量走完整链路", async () => {
  const cache = join(tmp, "c8.json");
  const r = await embedCorpus([doc(1), doc(2)], createLocalEmbedder(), { cachePath: cache, maxBodyChars: 100 });
  assert.equal(r.vectors.size, 2);
  assert.ok((r.vectors.get(1)?.length ?? 0) > 0);
});
