/**
 * 嵌入后端三档（#583）：local（默认，零依赖零网络）/ ollama（本机语义模型）/ api（OpenAI 兼容）。
 *
 * **为什么默认不是真模型**：这条能力的入口有三处要开箱可用——CI 门禁、无配置的本地手查、
 * issue 打开时的 Action。而本仓库的运行面是：边车零 npm 运行时依赖、Actions 存储额度 500MB、
 * CI 里没有任何向量 API key。任何一个"默认档需要下载模型或需要 key"的方案，都会让
 * "建 issue 前先查重"落不了地。所以默认档是内置编码器（字符 n-gram 哈希），
 * 把精度更高的两档留给显式选择（--backend / tuning.json）。
 *
 * **内置编码器的能力边界要说清**：它判的是**词面重合**（含中文二元组），能抓住
 * "同一句话换个断句/换几个词"的重复；抓不住"同因不同词"的语义重复——那正是
 * ollama / api 两档的存在理由。这不是实现瑕疵，是零依赖的代价，写在文档里让人选。
 *
 * 三档产出同一形状：L2 归一化稠密向量，比较一律走余弦。**缓存按 id 指纹分键**——
 * 换后端即换向量空间，跨空间比对不报错、只给出静默错误的相似度，这是指纹进缓存的首要原因。
 */

/** 嵌入后端：id 是缓存分键的指纹（必须唯一标识"向量空间"，含后端/模型/版本）。 */
export interface Embedder {
  readonly id: string;
  /** 单次请求的文本条数上限（各家 API 不一；本地编码器无限制）。 */
  readonly maxBatch: number;
  embed(texts: readonly string[]): Promise<number[][]>;
}

/** 本地编码器维度（与主工程 MemoryStoreService.EmbeddingDims 同口径，便于将来换真模型时对齐）。 */
export const LOCAL_DIMS = 512;

/** FNV-1a 32 位：稳定无依赖。同输入同输出是缓存能复用的先决条件（Math.random 那类都不行）。 */
export function fnv1a(text: string): number {
  let h = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h >>> 0;
}

/** CJK 单字停用集：高频虚词，字面重合度高但零判别力（进向量只会抬高所有对的相似度）。 */
const CJK_STOP = new Set("的了是在和有与及就不都也这那为对到个中上或者吗呢啊把被从而且但以于其之则并一我你他她它个里外时后前能会要".split(""));

/** 拉丁停用词（短表，只挡最高频的那批）。 */
const ASCII_STOP = new Set([
  "the", "and", "for", "not", "with", "that", "this", "are", "was", "were", "but", "you", "have", "has",
  "its", "from", "when", "then", "into", "out", "all", "any", "can", "will", "would", "should", "could",
  "been", "they", "them", "than", "there", "here", "what", "which", "who", "how", "why", "one", "two",
]);

/** 是否 CJK 字符：码点判据（比正则里的生僻边界字可读，也不依赖编辑器的字符保真）。 */
function isCjk(ch: string): boolean {
  const c = ch.codePointAt(0) ?? 0;
  return (
    (c >= 0x3040 && c <= 0x30ff) || // 日文假名（同属"词间无空格"文字，一并按 CJK 切）
    (c >= 0x3400 && c <= 0x4dbf) || // CJK 扩展 A
    (c >= 0x4e00 && c <= 0x9fff) || // CJK 基本区
    (c >= 0xf900 && c <= 0xfaff) // 兼容表意文字
  );
}
const WORD_RE = /[a-z0-9]/;

/**
 * 分词：拉丁/数字连续串成词（≥2 字符、去停用词）；CJK 连续段出单字 + 二元组。
 * 单字负责召回（少一个字的说法也命中），二元组负责精度（"重启"与"重试"不再混同）。
 * 纯函数：同一文本任何时候都得到同一序列（缓存可复用的前提）。
 */
export function tokenize(text: string): string[] {
  const s = text.normalize("NFKC").toLowerCase();
  const out: string[] = [];
  let i = 0;
  while (i < s.length) {
    const ch = s[i]!;
    if (isCjk(ch)) {
      let j = i;
      while (j < s.length && isCjk(s[j]!)) j++;
      const run = s.slice(i, j);
      for (let k = 0; k < run.length; k++) {
        const c = run[k]!;
        if (!CJK_STOP.has(c)) out.push(c);
        // 二元组：两端都停用才丢（"容的"这种跨停用词的组合仍有判别力）
        if (k + 1 < run.length && (!CJK_STOP.has(c) || !CJK_STOP.has(run[k + 1]!))) out.push(run.slice(k, k + 2));
      }
      i = j;
      continue;
    }
    if (WORD_RE.test(ch)) {
      let j = i;
      while (j < s.length && WORD_RE.test(s[j]!)) j++;
      const w = s.slice(i, j);
      if (w.length >= 2 && !ASCII_STOP.has(w)) out.push(w);
      i = j;
      continue;
    }
    i++; // 标点、空白、emoji 一律丢弃
  }
  return out;
}

/** L2 归一化（零向量原样返回：调用方按"无信息"处理，余弦自然给 0）。 */
export function l2normalize(v: number[]): number[] {
  let sum = 0;
  for (const x of v) sum += x * x;
  if (sum === 0) return v;
  const inv = 1 / Math.sqrt(sum);
  return v.map((x) => x * inv);
}

/**
 * 内置编码器：特征哈希（FNV-1a → 维度 + 符号）上的次线性 TF 权重。
 * 用 `1 + log(tf)` 而非纯 TF：重复出现十次不该等于长十倍的权重。
 * **刻意不做 IDF**：IDF 是全语料统计量，语料一变缓存里所有旧向量就失真，
 * 而缓存的全部价值在于"没变的 issue 不必重算"。权重只依赖单条文本，缓存才稳定。
 */
export function localVector(text: string, dims = LOCAL_DIMS): number[] {
  const v = new Array<number>(dims).fill(0);
  const tf = new Map<string, number>();
  for (const t of tokenize(text)) tf.set(t, (tf.get(t) ?? 0) + 1);
  for (const [token, count] of tf) {
    const h = fnv1a(token);
    const idx = h % dims;
    const sign = (h & 0x80000000) !== 0 ? -1 : 1; // 符号位做双向散列，压低碰撞的系统性偏差
    v[idx] = (v[idx] ?? 0) + sign * (1 + Math.log(count));
  }
  return l2normalize(v);
}

export function createLocalEmbedder(dims = LOCAL_DIMS): Embedder {
  return {
    id: `local-ngram-hash-v1-d${dims}`,
    maxBatch: Number.MAX_SAFE_INTEGER,
    embed: (texts) => Promise.resolve(texts.map((t) => localVector(t, dims))),
  };
}

/** ollama 批量嵌入（/api/embed）；缺 /api/embed 的旧版本会 404，由 resolveEmbedder 的探针降级。 */
export function createOllamaEmbedder(baseUrl: string, model: string, fetchImpl: typeof fetch = fetch): Embedder {
  const base = baseUrl.replace(/\/$/, "");
  return {
    id: `ollama:${base}|${model}`,
    maxBatch: 32,
    embed: async (texts) => {
      const resp = await fetchImpl(`${base}/api/embed`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ model, input: [...texts] }),
      });
      if (!resp.ok) throw new Error(`ollama HTTP ${resp.status} ${(await resp.text().catch(() => "")).slice(0, 120)}`);
      const data = (await resp.json()) as { embeddings?: number[][] };
      const list = data.embeddings;
      if (!Array.isArray(list) || list.length !== texts.length) throw new Error("ollama 返回条数与请求不符");
      // ollama 不保证输出已归一化（各模型不一），统一在客户端归一，余弦才可比
      return list.map((e) => l2normalize(e));
    },
  };
}

/** OpenAI 兼容 /embeddings（硅基流动 / DashScope / OpenAI 等）。 */
export function createApiEmbedder(
  baseUrl: string,
  model: string,
  apiKey: string,
  fetchImpl: typeof fetch = fetch,
): Embedder {
  const base = baseUrl.replace(/\/$/, "");
  return {
    id: `api:${base}|${model}`,
    maxBatch: 64,
    embed: async (texts) => {
      const resp = await fetchImpl(`${base}/embeddings`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Authorization: `Bearer ${apiKey}` },
        body: JSON.stringify({ model, input: [...texts] }),
      });
      if (!resp.ok) throw new Error(`embeddings HTTP ${resp.status} ${(await resp.text().catch(() => "")).slice(0, 120)}`);
      const data = (await resp.json()) as { data?: Array<{ index?: number; embedding?: number[] }> };
      const rows = data.data;
      if (!Array.isArray(rows) || rows.length !== texts.length) throw new Error("embeddings 返回条数与请求不符");
      // 按 index 归位：OpenAI 兼容端点未必保证顺序（规范里 index 才是权威）
      const out = new Array<number[]>(rows.length);
      rows.forEach((r, i) => {
        const at = typeof r.index === "number" && r.index >= 0 && r.index < rows.length ? r.index : i;
        out[at] = l2normalize(r.embedding ?? []);
      });
      return out;
    },
  };
}

export type BackendId = "local" | "ollama" | "api";

export interface EmbedConfig {
  backend: BackendId;
  ollamaBaseUrl: string;
  ollamaModel: string;
  apiBaseUrl: string;
  apiModel: string;
  apiKey: string;
}

export interface ResolvedEmbedder {
  embedder: Embedder;
  /** 降级说明（人话，随结果回带）——静默降级会让人拿着 local 的结论以为是语义模型的结论。 */
  notes: string[];
}

/**
 * 选定嵌入后端，**在任何向量被计算之前**完成探针与降级。
 *
 * 降级必须发生在整批之前，不能在批中途：中途换后端 = 同一批向量分属两个空间，
 * 比对结果既不报错也无意义。所以这里用一次最小探针（单条短文本）确认可用性，
 * 不可用即整批落到内置编码器，并把原因写进 notes。
 */
export async function resolveEmbedder(cfg: EmbedConfig, fetchImpl: typeof fetch = fetch): Promise<ResolvedEmbedder> {
  const notes: string[] = [];
  if (cfg.backend === "local") return { embedder: createLocalEmbedder(), notes };

  if (cfg.backend === "api") {
    if (cfg.apiKey.trim().length === 0) {
      notes.push("api 后端未提供 key，已降级为内置编码器（--api-key / SD_DEDUP_API_KEY）");
      return { embedder: createLocalEmbedder(), notes };
    }
    const embedder = createApiEmbedder(cfg.apiBaseUrl, cfg.apiModel, cfg.apiKey, fetchImpl);
    const probe = await probeBackend(embedder);
    if (probe !== null) {
      notes.push(`api 后端不可用（${probe}），已降级为内置编码器`);
      return { embedder: createLocalEmbedder(), notes };
    }
    return { embedder, notes };
  }

  const embedder = createOllamaEmbedder(cfg.ollamaBaseUrl, cfg.ollamaModel, fetchImpl);
  const probe = await probeBackend(embedder);
  if (probe !== null) {
    notes.push(`ollama 不可用（${probe}），已降级为内置编码器`);
    return { embedder: createLocalEmbedder(), notes };
  }
  return { embedder, notes };
}

/** 探针：返回 null = 可用，否则返回失败原因。 */
async function probeBackend(embedder: Embedder): Promise<string | null> {
  try {
    const out = await embedder.embed(["probe"]);
    const first = out[0];
    if (!Array.isArray(first) || first.length === 0) return "返回空向量";
    return null;
  } catch (err) {
    return (err as Error).message;
  }
}
