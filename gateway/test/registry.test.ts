import assert from "node:assert/strict";
import { test } from "node:test";
import { mkdtempSync, writeFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { AGENTS, findAgent, resolveOnPath, resolveExe, expandEnvVars, isInstalled } from "../src/registry.ts";

test("注册表：dsh 条目形状（#175）——仅 ACP、allow、ContentBlock[]、别名无裸 dsh", () => {
  const dsh = findAgent("dsh");
  assert.ok(dsh, "dsh 未注册");
  assert.equal(dsh!.displayName, "DeepSeek DSH");
  assert.deepEqual(dsh!.aliases, ["deepseek", "深度求索"]); // 裸 "dsh" 会子串命中 "handshake"，禁收
  assert.equal(dsh!.channels.length, 1);
  assert.equal(dsh!.channels[0]!.kind, "acp");
  assert.equal(dsh!.channels[0]!.args, "--profile acp");
  // 通道解析只探 command 一个名字：必须带扩展名，否则 resolveDirs 里探 bin\dsh 落空（ENOENT 实测）
  assert.equal(dsh!.channels[0]!.command, "dsh.cmd");
  assert.equal(dsh!.channels[0]!.permission, "allow");
  assert.equal(dsh!.channels[0]!.promptBlocks, true);
  assert.ok(dsh!.resolveDirs!.some((d) => d.includes("DeepSeek Harness")));
});

test("注册表：agent id 唯一", () => {
  const ids = AGENTS.map((a) => a.id);
  assert.equal(new Set(ids).size, ids.length);
});

test("注册表：既有 7 agent 未配 resolveDirs（行为不回归）", () => {
  for (const a of AGENTS.filter((x) => x.id !== "dsh")) {
    assert.equal(a.resolveDirs, undefined, `${a.id} 不应带 resolveDirs`);
  }
});

test("双路解析：PATH 未命中时 resolveDirs（%VAR% 展开）兜底命中", () => {
  const dir = mkdtempSync(join(tmpdir(), "sd-registry-"));
  try {
    writeFileSync(join(dir, "dsh.cmd"), "@echo off\r\n");
    process.env.SD_TEST_DIR = dir;
    // 平台无关断言：变量被展开为目录本体（分隔符随平台，不做字面量拼接比较）
    assert.equal(expandEnvVars("%SD_TEST_DIR%"), dir);
    assert.ok(expandEnvVars("%SD_TEST_DIR%\\x").startsWith(dir));
    const hit = resolveExe(["dsh", "dsh.cmd"], ["%SD_TEST_DIR%\\nonexistent", "%SD_TEST_DIR%"]);
    assert.ok(hit !== null && hit.endsWith("dsh.cmd"));
    // 未定义变量保留原样，不抛错
    assert.equal(resolveExe(["dsh"], ["%SD_UNDEFINED_VAR%\\bin"]), null);
  } finally {
    delete process.env.SD_TEST_DIR;
    rmSync(dir, { recursive: true, force: true });
  }
});

test("双路解析：两路皆空返回 null，isInstalled=false", () => {
  assert.equal(resolveExe(["sd-definitely-not-exist-xyz"], ["%SD_UNDEFINED_VAR%\\bin"]), null);
  const fake = { id: "x", displayName: "x", aliases: [], cliExes: ["sd-definitely-not-exist-xyz"], channels: [], resolveDirs: ["%SD_UNDEFINED_VAR%\\bin"] };
  assert.equal(isInstalled(fake), false);
});

test("等价防回归：无 resolveDirs 的 agent，resolveExe 与 resolveOnPath 同判", () => {
  for (const a of AGENTS.filter((x) => x.resolveDirs === undefined)) {
    assert.equal(resolveExe(a.cliExes), resolveOnPath(a.cliExes), `${a.id} 等价性破坏`);
    assert.equal(isInstalled(a), resolveOnPath(a.cliExes) !== null);
  }
});
