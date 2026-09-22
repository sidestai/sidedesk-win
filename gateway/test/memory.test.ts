import assert from "node:assert/strict";
import { mkdtempSync, writeFileSync, mkdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { after, before, test } from "node:test";
import { escapeLike, readMaterials, recallMemory, scoreChunk, tokenizeQuery } from "../src/context/memory.ts";

const dir = mkdtempSync(join(tmpdir(), "sd-gw-mem-"));
const dbPath = join(dir, "memory.db");
const materials = join(dir, "materials");

before(() => {
  // 复刻 MemoryStoreService 的库结构，写入两条文档
  const db = new DatabaseSync(dbPath);
  db.exec(`
    CREATE TABLE memory_doc(id INTEGER PRIMARY KEY, source TEXT UNIQUE, title TEXT, md_path TEXT, content_hash TEXT, created_at TEXT);
    CREATE TABLE memory_chunk(id INTEGER PRIMARY KEY, doc_id INTEGER, seq INTEGER, title TEXT, content TEXT);
  `);
  db.prepare("INSERT INTO memory_doc(id,source,title) VALUES(1,'a','绿屏排查')").run();
  db.prepare("INSERT INTO memory_doc(id,source,title) VALUES(2,'b','网关设计')").run();
  db.prepare("INSERT INTO memory_chunk(doc_id,seq,title,content) VALUES(1,0,'结论','绿屏大概率是测试泄漏的残留实例导致')").run();
  db.prepare("INSERT INTO memory_chunk(doc_id,seq,title,content) VALUES(2,0,'路由','三通道 ACP MCP CLI 逐级回退')").run();
  db.close();

  mkdirSync(materials, { recursive: true });
  writeFileSync(join(materials, "arch.md"), "# 架构摘要\n网关边车分层。");
  process.env["SD_MEMORY_DB"] = dbPath;
  process.env["SD_MATERIALS_DIR"] = materials;
});

after(() => {
  delete process.env["SD_MEMORY_DB"];
  delete process.env["SD_MATERIALS_DIR"];
});

test("分词：CJK 长词切双字组，英文整词保留", () => {
  assert.deepEqual(tokenizeQuery("绿屏 排查，memory"), ["绿屏", "排查", "memory"]);
  assert.deepEqual(tokenizeQuery("记忆存储"), ["记忆", "忆存", "存储"]);
  // 整句中文：标点切分后再 bigram（否则 LIKE 永不命中）
  const toks = tokenizeQuery("依据记忆，说明方案");
  assert.ok(toks.includes("记忆"));
  assert.ok(toks.includes("说明"));
  assert.ok(!toks.some((t) => t.length > 4), "不应保留长句短语 token");
  assert.equal(escapeLike("100%_x"), "100\\%\\_x");
  assert.equal(scoreChunk("含绿屏内容", "无关", ["绿屏"]), 1);
  assert.equal(scoreChunk("无关", "绿屏标题", ["绿屏"]), 3);
});

test("召回：命中正确文档并带来源标注", () => {
  const out = recallMemory("绿屏 排查");
  assert.ok(out);
  assert.ok(out!.includes("绿屏排查"));
  assert.ok(out!.includes("残留实例"));
  assert.ok(!out!.includes("三通道"), "无关文档不应入选");
});

test("召回：无命中/空查询返回 null", () => {
  assert.equal(recallMemory("完全不存在的词汇xyz"), null);
  assert.equal(recallMemory("   "), null);
});

test("召回：库不存在时静默返回 null（不抛）", () => {
  const saved = process.env["SD_MEMORY_DB"];
  process.env["SD_MEMORY_DB"] = join(dir, "not-exist.db");
  try {
    assert.equal(recallMemory("任意"), null);
  } finally {
    process.env["SD_MEMORY_DB"] = saved;
  }
});

test("物料：读取最近 md 并带文件名标注", () => {
  const out = readMaterials();
  assert.ok(out);
  assert.ok(out!.includes("### arch.md"));
  assert.ok(out!.includes("网关边车分层"));
});

test("物料：目录不存在返回 null", () => {
  const saved = process.env["SD_MATERIALS_DIR"];
  process.env["SD_MATERIALS_DIR"] = join(dir, "no-such-dir");
  try {
    assert.equal(readMaterials(), null);
  } finally {
    process.env["SD_MATERIALS_DIR"] = saved;
  }
});
