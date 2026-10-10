import assert from "node:assert/strict";
import { test } from "node:test";
import { findMarkedComment, upsertIssueComment, type CommentOptions } from "../src/dedup/notify.ts";
import { COMMENT_MARKER, renderComment, renderMatches } from "../src/dedup/report.ts";

/**
 * 评论投递：幂等是硬要求——Action 在 issue 编辑时会重跑，
 * 每次都新发一条会把"提示"变成"刷屏"。
 */

function jsonResp(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

const opts: CommentOptions = { repo: "o/r", number: 7, body: `${COMMENT_MARKER}\n新内容`, token: "t" };

test("report：评论体带标记与'提示不是判定'的声明", () => {
  const body = renderComment({ title: "t", number: 7 }, [], { embedderId: "local-x", corpusSize: 3, thresholds: { duplicate: 0.52, related: 0.44 } });
  assert.ok(body.startsWith(COMMENT_MARKER));
  assert.match(body, /提示不是判定/);
  assert.match(body, /### 相似 issue 检查（#7）/);
});

test("report：相似项表格转义竖线（标题里的 | 会把表格切错列）", () => {
  const md = renderMatches({ title: "t" }, [{ number: 1, title: "a|b", score: 0.9, verdict: "duplicate" }], {
    embedderId: "x",
    corpusSize: 1,
    thresholds: { duplicate: 0.52, related: 0.44 },
  });
  assert.match(md, /#1 a\\\|b/);
});

test("findMarkedComment：按标记找旧评论（不按作者——作者名随 token 而变）", async () => {
  const impl = (async () =>
    jsonResp([
      { id: 1, body: "别人写的评论" },
      { id: 2, body: `${COMMENT_MARKER}\n上次的结果` },
    ])) as unknown as typeof fetch;
  assert.equal(await findMarkedComment({ ...opts, fetchImpl: impl }), 2);
});

test("findMarkedComment：读失败当没有（宁可多发一条，也不因读失败中断检查）", async () => {
  const impl = (async () => new Response("nope", { status: 500 })) as unknown as typeof fetch;
  assert.equal(await findMarkedComment({ ...opts, fetchImpl: impl }), null);
});

test("upsert：无旧评论 → 新建", async () => {
  const calls: string[] = [];
  const impl = (async (url: string | URL | Request, init?: RequestInit) => {
    calls.push(`${init?.method ?? "GET"} ${String(url)}`);
    if (String(url).includes("/comments?")) return jsonResp([]);
    return jsonResp({ id: 42 });
  }) as unknown as typeof fetch;
  const r = await upsertIssueComment({ ...opts, fetchImpl: impl });
  assert.deepEqual(r, { action: "created", commentId: 42 });
  assert.ok(calls.some((c) => c.startsWith("POST") && c.includes("/issues/7/comments")));
});

test("upsert：内容相同 → 不改写、不发写请求（没变化就不消耗额度）", async () => {
  const calls: string[] = [];
  const impl = (async (url: string | URL | Request, init?: RequestInit) => {
    calls.push(`${init?.method ?? "GET"} ${String(url)}`);
    if (String(url).includes("/comments?")) return jsonResp([{ id: 5, body: `${COMMENT_MARKER}\n新内容` }]);
    return jsonResp({ id: 5, body: `${COMMENT_MARKER}\n新内容` });
  }) as unknown as typeof fetch;
  const r = await upsertIssueComment({ ...opts, fetchImpl: impl });
  assert.deepEqual(r, { action: "unchanged", commentId: 5 });
  assert.ok(!calls.some((c) => c.startsWith("PATCH")), "内容一致不该 PATCH");
});

test("upsert：内容变化 → 就地改写（不新发，避免编辑一次多一条评论）", async () => {
  const calls: string[] = [];
  const impl = (async (url: string | URL | Request, init?: RequestInit) => {
    calls.push(`${init?.method ?? "GET"} ${String(url)}`);
    if (String(url).includes("/comments?")) return jsonResp([{ id: 5, body: `${COMMENT_MARKER}\n旧内容` }]);
    if (init?.method === "PATCH") return jsonResp({ id: 5 });
    return jsonResp({ id: 5, body: `${COMMENT_MARKER}\n旧内容` });
  }) as unknown as typeof fetch;
  const r = await upsertIssueComment({ ...opts, fetchImpl: impl });
  assert.deepEqual(r, { action: "updated", commentId: 5 });
  assert.ok(calls.some((c) => c.startsWith("PATCH") && c.includes("/issues/comments/5")));
});

test("upsert：写失败抛错并带状态码（由调用方决定是否放行）", async () => {
  const impl = (async (url: string | URL | Request, init?: RequestInit) => {
    if (String(url).includes("/comments?") && init?.method === undefined) return jsonResp([]);
    return new Response("forbidden", { status: 403 });
  }) as unknown as typeof fetch;
  await assert.rejects(() => upsertIssueComment({ ...opts, fetchImpl: impl }), /403/);
});
