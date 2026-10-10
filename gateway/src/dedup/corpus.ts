import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import type { Embedder } from "./embed.ts";

/**
 * 语料层（#583）：把 open issue 拉下来、切成被嵌入的文本、算成向量，并缓存。
 *
 * **拉取走 REST 而不是 gh CLI**：CI 门禁早已因为"节点没装 gh 就必红"吃过一次亏（#568），
 * 这里不再引入二进制依赖——token 从环境变量来，请求走 Node 全局 fetch（边车既有做法）。
 *
 * **缓存按嵌入后端指纹分键**（见 embed.ts）：换后端 = 换向量空间，旧向量对新后端无效。
 * 指纹不匹配时整份缓存作废，而不是逐条比对——静默跨空间比对给出的是"看起来正常"的错结论，
 * 这类错最难发现，代价也最大。
 */

const MODULE_DIR = dirname(fileURLToPath(import.meta.url));

export interface IssueDoc {
  number: number;
  title: string;
  body: string;
  updatedAt: string;
  labels: string[];
  url: string;
}

/** GitHub REST 根（Actions 里由 GITHUB_API_URL 提供，本地默认 api.github.com）。 */
export function apiRoot(): string {
  const fromEnv = process.env["GITHUB_API_URL"];
  return (fromEnv !== undefined && fromEnv.length > 0 ? fromEnv : "https://api.github.com").replace(/\/$/, "");
}

/**
 * 嵌入文本：**标题两次 + 正文摘要**。
 *
 * 标题重复一次 = 权重加倍，这是实测得出的必要做法（标定见 docs/issue-dedup.md）：
 *   标题同文、正文另写的一对（真重复的典型形态）——标题只出现一次时全篇余弦 0.49，
 *   与"同库不同 bug 但共享术语"的噪声（0.43~0.53）**完全不区分**；
 *   标题加权 + 正文只取前 300 字后升到 0.63~0.67，噪声仍在 0.43 以下，这才有阈值可用。
 * 正文截短不是为了省 token，是为了不让它压过标题：正文长度随 issue 而变，
 * 让它主导等于让"写得啰嗦"稀释"讲的是什么"。
 */
export function issueText(doc: IssueDoc, maxBodyChars: number): string {
  return composeIssueText(doc.title, doc.body, maxBodyChars);
}

/**
 * 同一套组装：**待查的新文本也必须走这里**。
 * 只给语料加权、待查文本走原样是典型的静默退化——目标与语料不在同一权重空间，
 * 分数照算不误，只是低到抓不住（实测同一对：目标不加权 0.51 vs 两端一致 0.67）。
 */
export function composeIssueText(title: string, body: string, maxBodyChars: number): string {
  const trimmed = body.length > maxBodyChars ? body.slice(0, maxBodyChars) : body;
  return `${title}\n${title}\n${trimmed}`;
}

export interface FetchOptions {
  repo: string; // owner/name
  token: string;
  fetchImpl?: typeof fetch;
  apiRoot?: string;
  /** 分页上限（防"issue 上万"时把一次检查跑成爬虫）；每页 100 条。 */
  maxPages?: number;
}

interface RawIssue {
  number?: unknown;
  title?: unknown;
  body?: unknown;
  updated_at?: unknown;
  html_url?: unknown;
  labels?: unknown;
  pull_request?: unknown;
}

/** REST 原始对象 → 语料文档（字段全按 unknown 处理：外部接口的形状不归我们保证）。 */
function toDoc(r: RawIssue): IssueDoc | null {
  if (typeof r.number !== "number") return null;
  return {
    number: r.number,
    title: typeof r.title === "string" ? r.title : "",
    body: typeof r.body === "string" ? r.body : "",
    updatedAt: typeof r.updated_at === "string" ? r.updated_at : "",
    labels: Array.isArray(r.labels)
      ? r.labels
          .map((l) => (typeof l === "string" ? l : typeof l === "object" && l !== null ? String((l as { name?: unknown }).name ?? "") : ""))
          .filter((s) => s.length > 0)
      : [],
    url: typeof r.html_url === "string" ? r.html_url : "",
  };
}

/** 拉取全部 open issue（**不含 PR**：REST /issues 会把 PR 一并返回，靠 pull_request 字段区分）。 */
export async function fetchOpenIssues(opts: FetchOptions): Promise<IssueDoc[]> {
  const fetchImpl = opts.fetchImpl ?? fetch;
  const root = opts.apiRoot ?? apiRoot();
  const maxPages = opts.maxPages ?? 10;
  const out: IssueDoc[] = [];
  for (let page = 1; page <= maxPages; page++) {
    const url = `${root}/repos/${opts.repo}/issues?state=open&per_page=100&page=${page}`;
    const resp = await fetchImpl(url, {
      headers: {
        Accept: "application/vnd.github+json",
        Authorization: `Bearer ${opts.token}`,
        "User-Agent": "sidedesk-gateway-issue-dedup",
      },
    });
    if (!resp.ok) {
      throw new Error(`GitHub ${resp.status} 拉取 open issues 失败：${(await resp.text().catch(() => "")).slice(0, 160)}`);
    }
    const rows = (await resp.json()) as RawIssue[];
    if (!Array.isArray(rows) || rows.length === 0) break;
    for (const r of rows) {
      if (r.pull_request !== undefined) continue; // PR 不是 issue
      const doc = toDoc(r);
      if (doc !== null) out.push(doc);
    }
    if (rows.length < 100) break;
  }
  return out;
}

/**
 * 单条 issue（查已有 issue 时用）。首查的 issue 可能刚被关闭而不在 open 列表里，
 * 此时不能拿"列表里没有"当"无需检查"——被关闭不等于不会再被重复提出。
 */
export async function fetchIssue(number: number, opts: FetchOptions): Promise<IssueDoc | null> {
  const fetchImpl = opts.fetchImpl ?? fetch;
  const root = opts.apiRoot ?? apiRoot();
  const resp = await fetchImpl(`${root}/repos/${opts.repo}/issues/${number}`, {
    headers: {
      Accept: "application/vnd.github+json",
      Authorization: `Bearer ${opts.token}`,
      "User-Agent": "sidedesk-gateway-issue-dedup",
    },
  });
  if (!resp.ok) return null;
  return toDoc((await resp.json()) as RawIssue);
}

export interface EmbedCacheFile {
  /** 嵌入后端指纹（Embedder.id）：不匹配即整份作废 */
  fingerprint: string;
  entries: Record<string, { updatedAt: string; vector: number[] }>;
}

/** 默认缓存路径：gateway/.cache/（已 gitignore）。SD_DEDUP_CACHE 可覆盖；值为 "none" 即禁用缓存。 */
export function defaultCachePath(env: NodeJS.ProcessEnv = process.env): string {
  const fromEnv = env["SD_DEDUP_CACHE"];
  if (fromEnv !== undefined) {
    const t = fromEnv.trim();
    return t.toLowerCase() === "none" ? "" : t;
  }
  return resolve(MODULE_DIR, "..", "..", ".cache", "issue-dedup-embeddings.json");
}

export function loadEmbedCache(path: string, fingerprint: string): EmbedCacheFile | null {
  if (path.length === 0) return null;
  try {
    const parsed = JSON.parse(readFileSync(path, "utf8")) as EmbedCacheFile;
    if (parsed.fingerprint !== fingerprint || typeof parsed.entries !== "object" || parsed.entries === null) return null;
    return parsed;
  } catch {
    return null; // 缺失/损坏一律当"没有缓存"：缓存是加速手段，不该成为失败来源
  }
}

export function saveEmbedCache(path: string, cache: EmbedCacheFile): void {
  if (path.length === 0) return;
  try {
    mkdirSync(dirname(path), { recursive: true });
    writeFileSync(path, JSON.stringify(cache), "utf8");
  } catch {
    /* 写失败不影响本次结果 */
  }
}

export interface EmbedCorpusResult {
  vectors: Map<number, number[]>;
  /** 缓存命中/重算条数（观测用：命中率归零通常意味着指纹在漂） */
  hits: number;
  misses: number;
}

/**
 * 语料 → 向量（带增量缓存）。
 * 命中条件：同 issue 编号且 `updatedAt` 未变。issue 一旦被编辑，正文就变了，必须重算——
 * 用编号当键而不看时间戳，会让"改了标题的 issue"一直带着旧向量参与比对。
 */
export async function embedCorpus(
  docs: readonly IssueDoc[],
  embedder: Embedder,
  opts: { cachePath: string; maxBodyChars: number; save?: boolean },
): Promise<EmbedCorpusResult> {
  const cache = loadEmbedCache(opts.cachePath, embedder.id) ?? { fingerprint: embedder.id, entries: {} };
  const vectors = new Map<number, number[]>();
  const pending: IssueDoc[] = [];
  let hits = 0;
  for (const d of docs) {
    const hit = cache.entries[String(d.number)];
    if (hit !== undefined && hit.updatedAt === d.updatedAt && Array.isArray(hit.vector) && hit.vector.length > 0) {
      vectors.set(d.number, hit.vector);
      hits++;
    } else {
      pending.push(d);
    }
  }

  for (let i = 0; i < pending.length; i += embedder.maxBatch) {
    const chunk = pending.slice(i, i + embedder.maxBatch);
    const vecs = await embedder.embed(chunk.map((d) => issueText(d, opts.maxBodyChars)));
    chunk.forEach((d, k) => {
      const v = vecs[k] ?? [];
      vectors.set(d.number, v);
      cache.entries[String(d.number)] = { updatedAt: d.updatedAt, vector: v };
    });
  }

  // 清理已关闭/已删除 issue 的缓存条目：不清理的话缓存只增不减
  const alive = new Set(docs.map((d) => String(d.number)));
  for (const key of Object.keys(cache.entries)) if (!alive.has(key)) delete cache.entries[key];

  if (opts.save !== false) saveEmbedCache(opts.cachePath, cache);
  return { vectors, hits, misses: pending.length };
}
