import assert from "node:assert/strict";
import { mkdirSync, mkdtempSync, utimesSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { after, before, test } from "node:test";
import {
  clearResourceCache,
  readPrompt,
  readResourceText,
  readTuning,
  resetResourcesDir,
  tuningNumber,
  tuningString,
  tuningStrings,
} from "../src/config/resources.ts";

const dir = mkdtempSync(join(tmpdir(), "sd-res-"));
const promptsDir = join(dir, "prompts");

before(() => {
  mkdirSync(promptsDir, { recursive: true });
  writeFileSync(join(promptsDir, "classify.md"), "第一版提示词", "utf8");
  writeFileSync(
    join(dir, "tuning.json"),
    JSON.stringify({
      classify: { timeoutMs: 1234, cacheTtlMs: 5000, cacheMax: 7, confidenceThreshold: 0.8 },
      router: { taskPrefixes: ["任务 ", "口令 "], actionPattern: "修复|实现" },
    }),
    "utf8",
  );
  process.env["SD_RESOURCES_DIR"] = dir;
  resetResourcesDir();
  clearResourceCache();
});

after(() => {
  delete process.env["SD_RESOURCES_DIR"];
  resetResourcesDir();
  clearResourceCache();
});

test("读提示词：命中文件内容；缺失回退 fallback", () => {
  assert.equal(readPrompt("classify", "兜底"), "第一版提示词");
  assert.equal(readPrompt("not-exist", "兜底"), "兜底");
});

test("热加载：文件改动后下一次读取即生效（mtime 缓存失效）", () => {
  assert.equal(readPrompt("classify", "兜底"), "第一版提示词");
  // 修改文件并把 mtime 前推，模拟真实编辑
  writeFileSync(join(promptsDir, "classify.md"), "第二版提示词", "utf8");
  const future = new Date(Date.now() + 5000);
  utimesSync(join(promptsDir, "classify.md"), future, future);
  assert.equal(readPrompt("classify", "兜底"), "第二版提示词", "改文件应即刻生效，无需重启");
});

test("读调参：数字/字符串/字符串数组；缺失或非法回退默认值", () => {
  assert.equal(tuningNumber("classify", "timeoutMs", 3000), 1234);
  assert.equal(tuningNumber("classify", "confidenceThreshold", 0.6), 0.8);
  assert.equal(tuningNumber("classify", "notThere", 99), 99);
  assert.equal(tuningNumber("noSection", "x", 42), 42);
  assert.deepEqual(tuningStrings("router", "taskPrefixes", ["任务 "]), ["任务 ", "口令 "]);
  assert.deepEqual(tuningStrings("router", "missing", ["回退"]), ["回退"]);
  assert.equal(tuningString("router", "actionPattern", "回退"), "修复|实现");
  assert.equal(tuningString("router", "missing", "回退"), "回退");
});

test("调参热加载：改 tuning.json 后新值即刻生效", () => {
  writeFileSync(
    join(dir, "tuning.json"),
    JSON.stringify({ classify: { timeoutMs: 777 } }),
    "utf8",
  );
  const future = new Date(Date.now() + 5000);
  utimesSync(join(dir, "tuning.json"), future, future);
  assert.equal(tuningNumber("classify", "timeoutMs", 3000), 777);
});

test("损坏的 tuning.json：解析失败返回空（调用方逐项回退，不抛）", () => {
  writeFileSync(join(dir, "tuning.json"), "{ 这不是 json", "utf8");
  const future = new Date(Date.now() + 8000);
  utimesSync(join(dir, "tuning.json"), future, future);
  assert.deepEqual(readTuning(), {});
  assert.equal(tuningNumber("classify", "timeoutMs", 3000), 3000);
});

test("文件不存在：readResourceText 返回 null", () => {
  assert.equal(readResourceText("nope.md"), null);
});
