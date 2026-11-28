import assert from "node:assert/strict";
import { test } from "node:test";
import { AGENTS, findAgent } from "../src/registry.ts";
import { resolveSessionArgs } from "../src/sessions/resume.ts";
import type { SessionSpec } from "../src/sessions/types.ts";

const claudeSpec: SessionSpec = {
  kind: "claude-stream-json",
  command: "claude",
  args: "-p --verbose",
  resumeArgs: "--resume {id}",
};

test("不带 resume：原样返回声明的基础参数", () => {
  assert.equal(resolveSessionArgs(claudeSpec), "-p --verbose");
  assert.equal(resolveSessionArgs(claudeSpec, ""), "-p --verbose");
});

test("带 resume 且声明了模板：占位符换成 id 并追加在后", () => {
  assert.equal(resolveSessionArgs(claudeSpec, "abc-123"), "-p --verbose --resume abc-123");
});

test("未声明 resumeArgs 的引擎：返回 null（调用方映 resume_unsupported，不假装恢复）", () => {
  const noResume: SessionSpec = { kind: "pi-rpc", command: "pi", args: "--mode rpc" };
  assert.equal(resolveSessionArgs(noResume, "abc-123"), null);
  // 不带 resume 时同一引擎照常可用
  assert.equal(resolveSessionArgs(noResume), "--mode rpc");
});

test("占位符出现多次：全部替换", () => {
  const twice: SessionSpec = { kind: "acp", command: "dsh", args: "", resumeArgs: "--from {id} --resume {id}" };
  assert.equal(resolveSessionArgs(twice, "s1"), "--from s1 --resume s1");
});

test("模板不含占位符：原样追加（不做隐式推断）", () => {
  const literal: SessionSpec = { kind: "acp", command: "dsh", args: "base", resumeArgs: "--continue" };
  assert.equal(resolveSessionArgs(literal, "s1"), "base --continue");
});

test("id 含替换模式字符：按字面替换（split/join，不当成替换模式）", () => {
  const s: SessionSpec = { kind: "acp", command: "dsh", args: "", resumeArgs: "--resume {id}" };
  assert.equal(resolveSessionArgs(s, "$&$1"), "--resume $&$1");
});

test("注册表：claude 声明 resumeArgs（恢复锚点可用）", () => {
  const claude = findAgent("claude");
  assert.ok(claude?.session, "claude 应声明会话通道");
  assert.ok(
    claude.session.resumeArgs?.includes("{id}"),
    "claude 的 resumeArgs 必须带 {id} 占位符，否则恢复 id 无处安放",
  );
});

test("注册表：未查证恢复语义的引擎不得声明 resumeArgs（宁缺毋滥）", () => {
  // 首批只声明 claude（--resume 是其 CLI 既有开关）。pi/opencode/dsh 的恢复语义未查证，
  // 声明了就会让宿主显示出可点的「恢复」入口——那比没有入口更糟。
  for (const id of ["pi", "opencode", "dsh"]) {
    const a = findAgent(id);
    assert.equal(a?.session?.resumeArgs, undefined, `${id} 不应在未查证前声明 resumeArgs`);
  }
});

test("注册表：声明了 resumeArgs 的引擎必须也有 session 通道", () => {
  for (const a of AGENTS) {
    if (a.session?.resumeArgs !== undefined) assert.ok(a.session, `${a.id} 有 resumeArgs 就必须有 session`);
  }
});
