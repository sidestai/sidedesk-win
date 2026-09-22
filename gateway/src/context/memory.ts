import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";

/**
 * 记忆读取（#69）：边车直读 md + sqlite 物料（不经 C# 中转——记忆层的存储即事实源）。
 * 库为 SideDesk 的 memory.db（MemoryStoreService 写入，表 memory_doc / memory_chunk），
 * 以只读连接打开（与宿主进程并发读安全）；召回语义与 C# 侧一致：
 * 查询按标点/空白分词 → 每词 LIKE 候选（ESCAPE 转义）→ 标题命中 ×3 加权评分 → 取前 k。
 * md 物料：约定目录（默认 %LocalAppData%\SideDesk\materials，SD_MATERIALS_DIR 可覆盖），
 * 取最近修改的若干 .md 拼入 materials 段（正文按需，不进 recall）。
 */

/** 记忆库路径：%LocalAppData%\SideDesk\memory.db（SD_MEMORY_DB 覆盖，测试用）。 */
export function memoryDbPath(): string {
  const override = process.env["SD_MEMORY_DB"];
  if (override !== undefined && override.length > 0) return override;
  const localAppData = process.env["LOCALAPPDATA"] ?? process.env["USERPROFILE"] ?? ".";
  return join(localAppData, "SideDesk", "memory.db");
}

/** 物料目录：%LocalAppData%\SideDesk\materials（SD_MATERIALS_DIR 覆盖）。 */
export function materialsDir(): string {
  const override = process.env["SD_MATERIALS_DIR"];
  if (override !== undefined && override.length > 0) return override;
  const localAppData = process.env["LOCALAPPDATA"] ?? process.env["USERPROFILE"] ?? ".";
  return join(localAppData, "SideDesk", "materials");
}

/**
 * 查询分词：空白/中英标点切分后，**CJK 长词再切双字组（bigram）**。
 * 为什么需要 bigram：中文无空格，按标点切出的整句短语（如"依据记忆一句话说明…"）
 * 做 LIKE 永远不命中；双字组是中文免分词检索的经典近似（"记忆存储" → 记忆/忆存/存储）。
 * 非 CJK（英文/数字）保持整词。去重并封顶 16 个 token（约束 SQL 规模）。
 */
export function tokenizeQuery(query: string): string[] {
  const raw = query
    .split(/[\s，。、；：？！,.;:?!【】（）()\[\]「」《》""'']+/)
    .map((t) => t.trim())
    .filter((t) => t.length >= 1);

  const tokens: string[] = [];
  for (const t of raw) {
    const isCjk = /[一-鿿]/.test(t);
    if (isCjk && t.length > 2) {
      for (let i = 0; i + 2 <= t.length; i++) tokens.push(t.slice(i, i + 2));
    } else {
      tokens.push(t);
    }
  }
  return [...new Set(tokens)].slice(0, 16);
}

/** LIKE 通配转义（\ % _），配合 ESCAPE '\'。 */
export function escapeLike(s: string): string {
  return s.replace(/\\/g, "\\\\").replace(/%/g, "\\%").replace(/_/g, "\\_");
}

/** 召回评分（与 C# ScoreChunk 同语义）：内容命中 +1，标题命中 +3。 */
export function scoreChunk(content: string, title: string, tokens: string[]): number {
  let score = 0;
  for (const tok of tokens) {
    if (content.toLowerCase().includes(tok.toLowerCase())) score += 1;
    if (title.toLowerCase().includes(tok.toLowerCase())) score += 3;
  }
  return score;
}

interface ChunkRow {
  doc_title: string;
  chunk_title: string;
  content: string;
}

/** 召回记忆片段并装配为 memory/recall 段内容；库不存在/无命中返回 null。 */
export function recallMemory(query: string, k = 3): string | null {
  const dbPath = memoryDbPath();
  if (!existsSync(dbPath)) return null;
  const tokens = tokenizeQuery(query);
  if (tokens.length === 0) return null;

  let db: DatabaseSync | null = null;
  try {
    db = new DatabaseSync(dbPath, { readOnly: true });
    const where = tokens.map((_, i) => `c.content LIKE $p${i} ESCAPE '\\' OR c.title LIKE $p${i} ESCAPE '\\'`).join(" OR ");
    const stmt = db.prepare(
      `SELECT d.title AS doc_title, c.title AS chunk_title, c.content AS content
       FROM memory_chunk c JOIN memory_doc d ON d.id = c.doc_id
       WHERE ${where} LIMIT 500`,
    );
    const params: Record<string, string> = {};
    tokens.forEach((tok, i) => (params[`$p${i}`] = `%${escapeLike(tok)}%`));
    const rows = stmt.all(params) as unknown as ChunkRow[];

    const scored = rows
      .map((r) => ({ ...r, score: scoreChunk(r.content, r.chunk_title, tokens) }))
      .filter((r) => r.score > 0)
      .sort((a, b) => b.score - a.score)
      .slice(0, k);
    if (scored.length === 0) return null;
    return scored.map((r) => `[${r.doc_title} / ${r.chunk_title}]\n${r.content}`).join("\n\n");
  } catch {
    return null; // 库结构不符/锁定：静默跳过（上下文缺该段不阻断任务）
  } finally {
    db?.close();
  }
}

/** 读取工程物料摘要：最近修改的 maxFiles 个 .md（每文件限 maxCharsPerFile 字符）。 */
export function readMaterials(maxFiles = 5, maxCharsPerFile = 1500): string | null {
  const dir = materialsDir();
  if (!existsSync(dir)) return null;
  try {
    const files = readdirSync(dir)
      .filter((f) => f.toLowerCase().endsWith(".md"))
      .map((f) => ({ path: join(dir, f), mtime: statSync(join(dir, f)).mtimeMs }))
      .sort((a, b) => b.mtime - a.mtime)
      .slice(0, maxFiles);
    if (files.length === 0) return null;
    return files
      .map((f) => {
        const body = readFileSync(f.path, "utf8").slice(0, maxCharsPerFile);
        return `### ${f.path.split(/[\\/]/).pop()}\n${body.trim()}`;
      })
      .join("\n\n");
  } catch {
    return null;
  }
}
