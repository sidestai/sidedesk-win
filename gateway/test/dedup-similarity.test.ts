import assert from "node:assert/strict";
import { test } from "node:test";
import { cosine, duplicateClusters, topMatches, verdictOf, type Candidate } from "../src/dedup/similarity.ts";

const T = { duplicate: 0.52, related: 0.44 };

test("cosine：同向为 1、正交为 0、反向为 -1", () => {
  assert.ok(Math.abs(cosine([1, 2], [2, 4]) - 1) < 1e-12);
  assert.equal(cosine([1, 0], [0, 1]), 0);
  assert.equal(cosine([1, 0], [-1, 0]), -1);
});

test("cosine：维度不一致或零向量返回 0 而非抛错（语料里混进坏向量不该炸掉整次检查）", () => {
  assert.equal(cosine([1, 2], [1, 2, 3]), 0);
  assert.equal(cosine([], []), 0);
  assert.equal(cosine([0, 0], [1, 1]), 0);
});

test("verdictOf：阈值边界取 ≥（等于即算命中）", () => {
  assert.equal(verdictOf(0.52, T), "duplicate");
  assert.equal(verdictOf(0.519, T), "related");
  assert.equal(verdictOf(0.44, T), "related");
  assert.equal(verdictOf(0.439, T), "distinct");
});

test("topMatches：排除自身、按分数降序、过滤 distinct、受 k 限制", () => {
  const corpus: Candidate[] = [
    { number: 1, title: "self", vector: [1, 0] },
    { number: 2, title: "near", vector: [0.99, 0.14] },
    { number: 3, title: "related", vector: [0.46, 0.8879] },
    { number: 4, title: "far", vector: [0, 1] },
  ];
  const m = topMatches([1, 0], corpus, { k: 5, thresholds: T, exclude: 1 });
  assert.deepEqual(
    m.map((x) => x.number),
    [2, 3],
    "自身被排除、distinct 不列出",
  );
  assert.equal(m[0]!.verdict, "duplicate");
  assert.equal(m[1]!.verdict, "related");
  assert.deepEqual(topMatches([1, 0], corpus, { k: 1, thresholds: T }).map((x) => x.number), [1], "k 截断且按分数排序（自身也在语料里时按分数排最前）");
});

test("topMatches：同分按编号稳定排序（报告不因遍历顺序抖动）", () => {
  const corpus: Candidate[] = [
    { number: 9, title: "b", vector: [1, 1] },
    { number: 3, title: "a", vector: [1, 1] },
  ];
  assert.deepEqual(topMatches([1, 1], corpus, { k: 2, thresholds: T }).map((x) => x.number), [3, 9]);
});

test("duplicateClusters：两两命中即连成簇，单条不入簇", () => {
  const items: Candidate[] = [
    { number: 1, title: "a", vector: [1, 0] },
    { number: 2, title: "b", vector: [1, 0.05] },
    { number: 3, title: "c", vector: [0, 1] },
  ];
  const c = duplicateClusters(items, 0.52);
  assert.equal(c.length, 1);
  assert.deepEqual(c[0]!.numbers, [1, 2]);
  assert.ok(c[0]!.weakest > 0.99);
});

test("duplicateClusters：传递闭包成簇，weakest 报出最弱边（簇的成色取决于最弱的边）", () => {
  // 1≈2、2≈3，但 1 与 3 只有约 0.53——仍算一簇，但 weakest 必须如实报 0.53 附近
  const items: Candidate[] = [
    { number: 1, title: "a", vector: [1, 0] },
    { number: 2, title: "b", vector: [0.85, 0.53] },
    { number: 3, title: "c", vector: [0.53, 0.85] },
  ];
  const c = duplicateClusters(items, 0.5);
  assert.equal(c.length, 1);
  assert.deepEqual(c[0]!.numbers, [1, 2, 3]);
  assert.ok(c[0]!.weakest < 0.56, `weakest 应是簇内最低相似度，实得 ${c[0]!.weakest}`);
});

test("duplicateClusters：全无关时返回空", () => {
  const items: Candidate[] = [
    { number: 1, title: "a", vector: [1, 0] },
    { number: 2, title: "b", vector: [0, 1] },
  ];
  assert.deepEqual(duplicateClusters(items, 0.52), []);
});

test("duplicateClusters：簇按 weakest 降序（成色好的排前面，先看值得看的）", () => {
  const items: Candidate[] = [
    { number: 1, title: "a", vector: [1, 0] },
    { number: 2, title: "b", vector: [1, 0.2] },
    { number: 10, title: "c", vector: [0, 1] },
    { number: 11, title: "d", vector: [0.02, 1] },
  ];
  const c = duplicateClusters(items, 0.52);
  assert.equal(c.length, 2);
  assert.deepEqual(c[0]!.numbers, [10, 11]);
});
