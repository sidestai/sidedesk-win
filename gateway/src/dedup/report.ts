import type { Cluster, Match } from "./similarity.ts";

/**
 * 结果渲染（#583）：markdown 输出，既给人看，也直接作为 issue 评论正文。
 *
 * 措辞的两条硬要求：
 * 1. **说清是"提示"不是"判定"**——相似度高的两条 issue 可能是同一病根的两种说法，
 *    也可能只是共用了一套术语。工具没有资格替人拍板合并或关闭。
 * 2. **把判据摆出来**（后端、阈值、相似度数值）——不给出处的高相似度无法被反驳，
 *    而一条无法被反驳的结论在工程上等于噪声。
 */

/** 评论标记：幂等更新的锚点（同标记的旧评论改写而非重发，避免每次编辑刷一条）。 */
export const COMMENT_MARKER = "<!-- issue-dedup -->";

export interface RenderMeta {
  embedderId: string;
  thresholds: { duplicate: number; related: number };
  notes?: string[];
  /** 语料条数（让人知道分母：17 个 open issue 里比出来的，和 500 个里比出来的，含义不同） */
  corpusSize: number;
}

const VERDICT_LABEL: Record<Match["verdict"], string> = {
  duplicate: "疑似重复",
  related: "相关",
  distinct: "无关",
};

/** 相似 issue 列表（issue 评论 / CLI 共用）。 */
export function renderMatches(subject: { title: string; number?: number }, matches: readonly Match[], meta: RenderMeta): string {
  const lines: string[] = [];
  if (matches.length === 0) {
    // 无命中也要带判据脚注：只写一句"没发现"，读者无从判断这是"查过了"还是"没查成"
    lines.push(`未发现相似 open issue（比对 ${meta.corpusSize} 条，阈值 ${fmt(meta.thresholds.related)}，后端 ${meta.embedderId}）。`);
    lines.push("");
    lines.push(footnote(meta));
    return lines.join("\n");
  }
  lines.push(`发现 ${matches.length} 条相似 open issue：`);
  lines.push("");
  lines.push("| 相似度 | 判定 | issue |");
  lines.push("|---|---|---|");
  for (const m of matches) {
    lines.push(`| ${fmt(m.score)} | ${VERDICT_LABEL[m.verdict]} | #${m.number} ${escapeCell(m.title)} |`);
  }
  lines.push("");
  lines.push(verdictSentence(matches, subject.number));
  lines.push("");
  lines.push(footnote(meta));
  return lines.join("\n");
}

/** 带评论标记的完整评论体（Action 用；CLI 打印时加 --marker 才带）。 */
export function renderComment(subject: { title: string; number?: number }, matches: readonly Match[], meta: RenderMeta): string {
  const head = subject.number === undefined ? "### 相似 issue 检查" : `### 相似 issue 检查（#${subject.number}）`;
  return [COMMENT_MARKER, head, "", renderMatches(subject, matches, meta)].join("\n");
}

function verdictSentence(matches: readonly Match[], number: number | undefined): string {
  const self = number === undefined ? "本条" : `#${number}`;
  const dup = matches.filter((m) => m.verdict === "duplicate");
  if (dup.length > 0) {
    const list = dup.map((m) => `#${m.number}`).join("、");
    return `> ${self}与 ${list} 的相似度已达"疑似重复"档。建议先读这几条——**若确为同一问题，请补充到较早的那条并关闭重复项**；若只是共用术语，忽略本提示即可。`;
  }
  return `> ${self}与上述 issue 只是相关，未到重复档。仅供参考。`;
}

function footnote(meta: RenderMeta): string {
  const parts = [
    `判据：余弦相似度 ≥ ${fmt(meta.thresholds.duplicate)} 判重复、≥ ${fmt(meta.thresholds.related)} 判相关；`,
    `后端 ${meta.embedderId}；`,
    `语料 ${meta.corpusSize} 条 open issue。`,
  ];
  if (meta.notes !== undefined && meta.notes.length > 0) parts.push(`降级说明：${meta.notes.join("；")}。`);
  parts.push("**本条目由工具自动生成，是提示不是判定。**");
  return `<sub>${parts.join("")}</sub>`;
}

/** 全量重复簇报告（scan）。 */
export function renderClusters(clusters: readonly Cluster[], meta: RenderMeta): string {
  if (clusters.length === 0) {
    return `未发现重复簇（比对 ${meta.corpusSize} 条 open issue，阈值 ${fmt(meta.thresholds.duplicate)}，后端 ${meta.embedderId}）。`;
  }
  const lines: string[] = [];
  lines.push(`发现 ${clusters.length} 个重复簇（阈值 ${fmt(meta.thresholds.duplicate)}，后端 ${meta.embedderId}，语料 ${meta.corpusSize} 条）：`);
  for (const c of clusters) {
    lines.push("");
    lines.push(`#### 簇（最弱边 ${fmt(c.weakest)}）`);
    c.numbers.forEach((n, i) => {
      lines.push(`- #${n} ${c.titles[i] ?? ""}`);
    });
  }
  lines.push("");
  lines.push("<sub>最弱边 = 簇内最低的成对相似度：它低说明这个簇是靠链式传递串起来的，可能混进了不同问题。</sub>");
  return lines.join("\n");
}

function fmt(n: number): string {
  return n.toFixed(2);
}

/** markdown 表格单元格转义：标题里的 | 会把表格切错列。 */
function escapeCell(s: string): string {
  return s.replace(/\|/g, "\\|").replace(/\r?\n/g, " ").trim();
}
