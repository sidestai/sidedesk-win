import assert from "node:assert/strict";
import { test } from "node:test";
import { looksLikeTask, route, stripPrefix } from "../src/router.ts";

test("任务前缀识别：中文冒号/英文冒号/空格均命中，普通听写不命中", () => {
  assert.equal(looksLikeTask("任务 修复登录bug"), true);
  assert.equal(looksLikeTask("任务：写个脚本"), true);
  assert.equal(looksLikeTask("任务:分析日志"), true);
  assert.equal(looksLikeTask("  任务 缩进也行"), true);
  assert.equal(looksLikeTask("今天天气不错"), false);
  assert.equal(looksLikeTask(""), false);
  assert.equal(looksLikeTask(null), false);
});

test("前缀剥离保留任务正文", () => {
  assert.equal(stripPrefix("任务 用claude修bug"), "用claude修bug");
  assert.equal(stripPrefix("任务：写脚本"), "写脚本");
  assert.equal(stripPrefix("无前缀文本"), "无前缀文本");
});

test("路由：点名命中且已安装 → 该 agent 首选通道", () => {
  const d = route("任务 用qoder 重构模块", ["claude", "qoder"]);
  assert.ok(d);
  assert.equal(d!.agentId, "qoder");
  assert.equal(d!.channelKind, "acp"); // qoder 首选 ACP
  assert.equal(d!.taskText, "用qoder 重构模块");
});

test("路由：最长别名优先（claude code 先于 claude），中文别名可点名", () => {
  const d1 = route("任务 claude code 跑测试", ["claude"]);
  assert.equal(d1!.agentId, "claude");
  const d2 = route("任务 让克劳德看看", ["claude"]);
  assert.equal(d2!.agentId, "claude");
  const d3 = route("任务 用豆包翻译", ["claude", "doubao"]);
  assert.equal(d3!.agentId, "doubao");
});

test("路由：未点名 → preferred（已安装）→ 任意已安装 → null", () => {
  assert.equal(route("任务 修bug", ["claude", "qoder"])!.agentId, "claude");
  assert.equal(route("任务 修bug", ["qoder"], "claude")!.agentId, "qoder");
  assert.equal(route("任务 修bug", []), null);
  assert.equal(route("任务   ", ["claude"]), null); // 只有前缀无正文
});

test("路由：点名了未安装的 agent → 回退 preferred", () => {
  const d = route("任务 用gemini查资料", ["claude"]);
  assert.equal(d!.agentId, "claude");
});
