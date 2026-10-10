/**
 * 相似度判定与重复簇聚合（#583）。纯函数、无 IO——阈值调到哪一档、边界怎么算，
 * 必须能被单测钉死；一旦掺进网络或文件读写，调参就只能靠"跑一次看看"。
 *
 * 判定分三档而不是二值（duplicate / related / distinct）：
 * 查重的实际用法是"给人看一份候选，让人决定要不要合并"，把"很像"和"有点像"压成
 * 一个布尔值，等于把该由人判的那一步偷偷替人判了。
 */

export type Verdict = "duplicate" | "related" | "distinct";

export interface Thresholds {
  /** ≥ 此值判为重复（查重的主判据） */
  duplicate: number;
  /** ≥ 此值判为相关（提示但不拦） */
  related: number;
}

/** 余弦相似度。维度不一致或任一为零向量时返回 0（不是抛错：语料里混进空向量不该炸掉整次检查）。 */
export function cosine(a: readonly number[], b: readonly number[]): number {
  if (a.length === 0 || a.length !== b.length) return 0;
  let dot = 0;
  let na = 0;
  let nb = 0;
  for (let i = 0; i < a.length; i++) {
    const x = a[i]!;
    const y = b[i]!;
    dot += x * y;
    na += x * x;
    nb += y * y;
  }
  if (na === 0 || nb === 0) return 0;
  return dot / Math.sqrt(na * nb);
}

export function verdictOf(score: number, t: Thresholds): Verdict {
  if (score >= t.duplicate) return "duplicate";
  return score >= t.related ? "related" : "distinct";
}

export interface Candidate {
  number: number;
  title: string;
  vector: readonly number[];
  updatedAt?: string;
}

export interface Match {
  number: number;
  title: string;
  score: number;
  verdict: Verdict;
  updatedAt?: string;
}

/**
 * 取最相似的 K 条。`exclude` 排除自身（查已有 issue 时必然要排除）；
 * 只返回 verdict ≠ distinct 的项——列出"相似度 0.03"的十条对读者是噪声。
 */
export function topMatches(
  target: readonly number[],
  corpus: readonly Candidate[],
  opts: { k: number; thresholds: Thresholds; exclude?: number },
): Match[] {
  const scored: Match[] = [];
  for (const c of corpus) {
    if (c.number === opts.exclude) continue;
    const score = cosine(target, c.vector);
    const verdict = verdictOf(score, opts.thresholds);
    if (verdict === "distinct") continue;
    scored.push({ number: c.number, title: c.title, score, verdict, updatedAt: c.updatedAt });
  }
  scored.sort((a, b) => b.score - a.score || a.number - b.number); // 同分按编号稳定排序
  return scored.slice(0, opts.k);
}

export interface Cluster {
  numbers: number[];
  titles: string[];
  /** 簇内的最低成对相似度——簇的"成色"取决于最弱的那条边，用最高分报告会好看但失真 */
  weakest: number;
}

/**
 * 全量重复簇：两两比对，成对 ≥ threshold 即连通（并查集传递闭包）。
 *
 * 传递闭包是刻意的：A≈B、B≈C 但 A 与 C 只有 0.5 时，三者仍算一个簇——
 * 重复 issue 的实际形态正是"同一病根的一串说法"，逐对报告会让人三次看到同一件事。
 * 代价是链式误聚（A-B-C-D 一路松连接），所以报告里给出 weakest 让人一眼看出簇有多松。
 */
export function duplicateClusters(items: readonly Candidate[], threshold: number): Cluster[] {
  const parent = new Map<number, number>();
  const find = (x: number): number => {
    let r = parent.get(x) ?? x;
    while (r !== (parent.get(r) ?? r)) r = parent.get(r) ?? r;
    if (r !== (parent.get(x) ?? x)) parent.set(x, r); // 路径压缩
    return r;
  };
  const union = (a: number, b: number): void => {
    const ra = find(a);
    const rb = find(b);
    if (ra !== rb) parent.set(rb, ra);
  };

  const pairKey = (a: number, b: number): string => `${Math.min(a, b)}-${Math.max(a, b)}`;
  const passed = new Map<string, number>();

  for (const it of items) if (!parent.has(it.number)) parent.set(it.number, it.number);
  for (let i = 0; i < items.length; i++) {
    for (let j = i + 1; j < items.length; j++) {
      const a = items[i]!;
      const b = items[j]!;
      const score = cosine(a.vector, b.vector);
      if (score < threshold) continue;
      union(a.number, b.number);
      passed.set(pairKey(a.number, b.number), score);
    }
  }

  const groups = new Map<number, Candidate[]>();
  for (const it of items) {
    const root = find(it.number);
    const g = groups.get(root);
    if (g === undefined) groups.set(root, [it]);
    else g.push(it);
  }

  const clusters: Cluster[] = [];
  for (const group of groups.values()) {
    if (group.length < 2) continue;
    let min = 1;
    for (let i = 0; i < group.length; i++) {
      for (let j = i + 1; j < group.length; j++) {
        const s = passed.get(pairKey(group[i]!.number, group[j]!.number));
        if (s !== undefined && s < min) min = s;
      }
    }
    const sorted = [...group].sort((a, b) => a.number - b.number);
    clusters.push({
      numbers: sorted.map((c) => c.number),
      titles: sorted.map((c) => c.title),
      weakest: min,
    });
  }
  clusters.sort((a, b) => b.weakest - a.weakest || a.numbers[0]! - b.numbers[0]!);
  return clusters;
}
