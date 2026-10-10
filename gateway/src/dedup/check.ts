import { tuningNumber, tuningString } from "../config/resources.ts";
import { resolveEmbedder, type BackendId, type EmbedConfig, type Embedder } from "./embed.ts";
import { defaultCachePath, composeIssueText, embedCorpus, fetchIssue, fetchOpenIssues, issueText, type IssueDoc } from "./corpus.ts";
import { duplicateClusters, topMatches, type Cluster, type Match, type Thresholds } from "./similarity.ts";

/**
 * 查重的配置解析与编排（#583）。
 *
 * **取值优先级：调用方显式参数（CLI/Action）> 环境变量 > tuning.json > 内置默认**。
 * 这条顺序的意义在于：环境变量放的是"随机器/随 CI 而变"的东西（API key、端点、缓存位置），
 * tuning.json 放的是"团队级标定"（阈值、K、正文截断），CLI 参数放"这一次实验"。
 * 三者混在一个来源里，调参就会变成改环境变量——而环境变量不进版本库，标定结果无法被 review。
 */

export interface DedupConfig {
  backend: BackendId;
  topK: number;
  thresholds: Thresholds;
  maxBodyChars: number;
  cachePath: string;
  embed: EmbedConfig;
}

export interface ConfigOverrides {
  backend?: BackendId;
  topK?: number;
  duplicateThreshold?: number;
  relatedThreshold?: number;
  maxBodyChars?: number;
  cachePath?: string;
  apiKey?: string;
  apiBaseUrl?: string;
  apiModel?: string;
  ollamaBaseUrl?: string;
  ollamaModel?: string;
}

/**
 * 各后端默认阈值。**必须分档**：余弦的量级随后端而变，同一套阈值跨后端没有意义。
 *
 * local 档实测标定（2026-10-10；语料=本仓库 20 个 open issue 的 190 对 + 16 组合成正负例；记录见 docs/issue-dedup.md）：
 *   正例 · 同一问题再报（标题同文/微改，正文重写/更长/整篇复述）0.58~0.99
 *   噪声 · 同库不同 bug 但共享术语（check-* 门禁基线过期这类）0.43  ← 噪声上限
 *   噪声 · 同话题不同问题 0.11 / 同一模块不同 bug 0.03 / 无关 0.00 / 真实语料里最高的一对 0.37
 * duplicate=0.52：高于噪声上限 0.09、低于最弱正例 0.06；related=0.44：贴噪声上限。
 * 取值刻意偏保守——误报（让人去合并两条不同的问题、甚至拦住 PR）比漏报贵得多。
 * **local 对换种说法的同一问题只给 0.04**（比无关对还低）——词面编码器的能力边界就在这里，
 * 调阈值调不出来；要抓这类重复必须切 ollama/api。
 *
 * 语义档（ollama / api）为经验值、**未经本机实测**（开发机无 ollama、无 key）：
 * bge-m3 一类的语义模型余弦普遍偏高（无关对常在 0.4~0.6，重复对 0.85+），
 * 首次切到语义档时请用 scan 复核实际分布后落进 tuning.json 覆盖。
 */
export const BACKEND_THRESHOLDS: Record<BackendId, Thresholds> = {
  local: { duplicate: 0.52, related: 0.44 },
  ollama: { duplicate: 0.82, related: 0.68 },
  api: { duplicate: 0.82, related: 0.68 },
};

const DEFAULT_TOP_K = 5;
/** 正文摘要长度：实测出来的取值，不是随手填的（标定见 corpus.ts issueText）。 */
const DEFAULT_MAX_BODY_CHARS = 300;

export function loadConfig(overrides: ConfigOverrides = {}, env: NodeJS.ProcessEnv = process.env): DedupConfig {
  const backendRaw = overrides.backend ?? env["SD_DEDUP_BACKEND"] ?? tuningString("dedup", "backend", "local");
  const backend: BackendId = backendRaw === "ollama" || backendRaw === "api" ? backendRaw : "local";
  const defaults = BACKEND_THRESHOLDS[backend];
  const embed: EmbedConfig = {
    backend,
    ollamaBaseUrl: overrides.ollamaBaseUrl ?? env["SD_DEDUP_OLLAMA_URL"] ?? tuningString("dedup", "ollamaBaseUrl", "http://127.0.0.1:11434"),
    ollamaModel: overrides.ollamaModel ?? env["SD_DEDUP_OLLAMA_MODEL"] ?? tuningString("dedup", "ollamaModel", "bge-m3"),
    apiBaseUrl: overrides.apiBaseUrl ?? env["SD_DEDUP_API_URL"] ?? tuningString("dedup", "apiBaseUrl", "https://api.siliconflow.cn/v1"),
    apiModel: overrides.apiModel ?? env["SD_DEDUP_API_MODEL"] ?? tuningString("dedup", "apiModel", "BAAI/bge-m3"),
    // key 只从显式参数/环境来，**不落 tuning.json**：tuning.json 是随包资源，会进版本库
    apiKey: overrides.apiKey ?? env["SD_DEDUP_API_KEY"] ?? "",
  };
  return {
    backend,
    topK: overrides.topK ?? tuningNumber("dedup", "topK", DEFAULT_TOP_K),
    thresholds: {
      duplicate: overrides.duplicateThreshold ?? tuningNumber("dedup", "duplicateThreshold", defaults.duplicate),
      related: overrides.relatedThreshold ?? tuningNumber("dedup", "relatedThreshold", defaults.related),
    },
    maxBodyChars: overrides.maxBodyChars ?? tuningNumber("dedup", "maxBodyChars", DEFAULT_MAX_BODY_CHARS),
    cachePath: overrides.cachePath ?? defaultCachePath(env),
    embed,
  };
}

export interface DedupDeps {
  repo: string;
  token: string;
  fetchImpl?: typeof fetch;
  apiRoot?: string;
  /** 测试用：绕开磁盘缓存 */
  saveCache?: boolean;
}

export interface CheckResult {
  matches: Match[];
  embedderId: string;
  thresholds: Thresholds;
  corpusSize: number;
  notes: string[];
  cache: { hits: number; misses: number };
}

export interface CheckInput {
  title: string;
  body?: string;
  /** 已有 issue 的编号：排除自身，且优先用仓库里的正文（避免命令行转义把正文改形） */
  number?: number;
}

/**
 * 查一段（或一条）issue 与全部 open issue 的相似度。
 * 后端选择在整批之前落定（见 embed.ts），中途不会换空间。
 */
export async function checkAgainstOpen(input: CheckInput, cfg: DedupConfig, deps: DedupDeps): Promise<CheckResult> {
  const { embedder, notes } = await resolveEmbedder(cfg.embed, deps.fetchImpl ?? fetch);
  const docs = await fetchOpenIssues({ repo: deps.repo, token: deps.token, fetchImpl: deps.fetchImpl, apiRoot: deps.apiRoot });

  const target = await resolveTarget(input, docs, cfg, deps, embedder);
  const corpus = docs.filter((d) => d.number !== input.number);
  const { vectors, hits, misses } = await embedCorpus(corpus, embedder, {
    cachePath: cfg.cachePath,
    maxBodyChars: cfg.maxBodyChars,
    save: deps.saveCache,
  });

  const candidates = corpus.map((d) => ({
    number: d.number,
    title: d.title,
    updatedAt: d.updatedAt,
    vector: vectors.get(d.number) ?? [],
  }));
  const matches = topMatches(target, candidates, { k: cfg.topK, thresholds: cfg.thresholds, exclude: input.number });
  return {
    matches,
    embedderId: embedder.id,
    thresholds: cfg.thresholds,
    corpusSize: corpus.length,
    notes,
    cache: { hits, misses },
  };
}

/** 待查文本的向量：给了编号就查仓库里的正文（命令行里的 --body 只是兜底），否则用传入的标题+正文。 */
async function resolveTarget(
  input: CheckInput,
  docs: readonly IssueDoc[],
  cfg: DedupConfig,
  deps: DedupDeps,
  embedder: Embedder,
): Promise<number[]> {
  if (input.number !== undefined) {
    const fromList = docs.find((d) => d.number === input.number);
    const doc = fromList ?? (await fetchIssue(input.number, { repo: deps.repo, token: deps.token, fetchImpl: deps.fetchImpl, apiRoot: deps.apiRoot }));
    if (doc !== null) {
      const [v] = await embedder.embed([issueText(doc, cfg.maxBodyChars)]);
      return v ?? [];
    }
    // 取不到原 issue（无权限/已删除）：退回传入文本，但这条路径必须留痕
  }
  const [v] = await embedder.embed([composeIssueText(input.title, input.body ?? "", cfg.maxBodyChars)]);
  return v ?? [];
}

export interface ScanResult {
  clusters: Cluster[];
  embedderId: string;
  thresholds: Thresholds;
  corpusSize: number;
  notes: string[];
  cache: { hits: number; misses: number };
}

/** 全量扫描：把 open issue 里互相判为重复的聚成簇（人按簇复核，比逐对读高效）。 */
export async function scanOpen(cfg: DedupConfig, deps: DedupDeps): Promise<ScanResult> {
  const { embedder, notes } = await resolveEmbedder(cfg.embed, deps.fetchImpl ?? fetch);
  const docs = await fetchOpenIssues({ repo: deps.repo, token: deps.token, fetchImpl: deps.fetchImpl, apiRoot: deps.apiRoot });
  const { vectors, hits, misses } = await embedCorpus(docs, embedder, {
    cachePath: cfg.cachePath,
    maxBodyChars: cfg.maxBodyChars,
    save: deps.saveCache,
  });
  const items = docs.map((d) => ({ number: d.number, title: d.title, updatedAt: d.updatedAt, vector: vectors.get(d.number) ?? [] }));
  return {
    clusters: duplicateClusters(items, cfg.thresholds.duplicate),
    embedderId: embedder.id,
    thresholds: cfg.thresholds,
    corpusSize: docs.length,
    notes,
    cache: { hits, misses },
  };
}
