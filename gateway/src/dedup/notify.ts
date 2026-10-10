import { apiRoot } from "./corpus.ts";
import { COMMENT_MARKER } from "./report.ts";

/**
 * 评论投递（#583）：把查重结果写到 issue 上。
 *
 * **幂等是硬要求**：Action 会在 issue 编辑时再跑一次（改个错别字就要重跑）。
 * 若每次都新发一条，"编辑三次换三条评论"——提示变成了刷屏，比不提示更糟。
 * 做法是标记锚点（COMMENT_MARKER）+ 就地改写；且正文一字未变时不发请求，
 * 让"没有变化"这条路不消耗 API 额度。
 */

export interface CommentResult {
  action: "created" | "updated" | "unchanged";
  commentId?: number;
}

export interface CommentOptions {
  repo: string;
  number: number;
  body: string;
  token: string;
  fetchImpl?: typeof fetch;
  apiRoot?: string;
}

function headers(token: string): Record<string, string> {
  return {
    Accept: "application/vnd.github+json",
    Authorization: `Bearer ${token}`,
    "Content-Type": "application/json",
    "User-Agent": "sidedesk-gateway-issue-dedup",
  };
}

/** 找到本工具此前留下的评论（按标记匹配，不按作者匹配——作者名会随 token 而变）。 */
export async function findMarkedComment(opts: CommentOptions): Promise<number | null> {
  const fetchImpl = opts.fetchImpl ?? fetch;
  const root = opts.apiRoot ?? apiRoot();
  for (let page = 1; page <= 10; page++) {
    const resp = await fetchImpl(`${root}/repos/${opts.repo}/issues/${opts.number}/comments?per_page=100&page=${page}`, {
      headers: headers(opts.token),
    });
    if (!resp.ok) return null; // 读不到就当没有：宁可多发一条，也不因读失败而中断检查
    const rows = (await resp.json()) as Array<{ id?: unknown; body?: unknown }>;
    if (!Array.isArray(rows) || rows.length === 0) return null;
    for (const r of rows) {
      if (typeof r.id === "number" && typeof r.body === "string" && r.body.includes(COMMENT_MARKER)) return r.id;
    }
    if (rows.length < 100) return null;
  }
  return null;
}

/** 写入（或改写）评论。 */
export async function upsertIssueComment(opts: CommentOptions): Promise<CommentResult> {
  const fetchImpl = opts.fetchImpl ?? fetch;
  const root = opts.apiRoot ?? apiRoot();
  const existing = await findMarkedComment(opts);
  if (existing !== null) {
    const current = await fetchImpl(`${root}/repos/${opts.repo}/issues/comments/${existing}`, { headers: headers(opts.token) });
    if (current.ok) {
      const payload = (await current.json()) as { body?: unknown };
      if (typeof payload.body === "string" && payload.body.trim() === opts.body.trim()) {
        return { action: "unchanged", commentId: existing };
      }
    }
    const resp = await fetchImpl(`${root}/repos/${opts.repo}/issues/comments/${existing}`, {
      method: "PATCH",
      headers: headers(opts.token),
      body: JSON.stringify({ body: opts.body }),
    });
    if (!resp.ok) throw new Error(`GitHub ${resp.status} 改写评论失败：${(await resp.text().catch(() => "")).slice(0, 160)}`);
    return { action: "updated", commentId: existing };
  }
  const resp = await fetchImpl(`${root}/repos/${opts.repo}/issues/${opts.number}/comments`, {
    method: "POST",
    headers: headers(opts.token),
    body: JSON.stringify({ body: opts.body }),
  });
  if (!resp.ok) throw new Error(`GitHub ${resp.status} 发表评论失败：${(await resp.text().catch(() => "")).slice(0, 160)}`);
  const created = (await resp.json()) as { id?: unknown };
  return { action: "created", commentId: typeof created.id === "number" ? created.id : undefined };
}
