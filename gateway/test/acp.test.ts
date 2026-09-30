import assert from "node:assert/strict";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { runAcp, buildSpawn, pickPermissionOption, type AcpPermissionOption } from "../src/channels/acp.ts";
import type { ChannelSpec } from "../src/registry.ts";
import type { AgentEvent } from "../src/channels/cli.ts";

const FIXTURE = fileURLToPath(new URL("./fixtures/fake-acp.mjs", import.meta.url));
// runAcp 对 ch.args 按 " " 切分——夹具路径不得含空格（本仓库布局保证）
const spec = (mode: string, extra?: Partial<ChannelSpec>): ChannelSpec => ({
  kind: "acp",
  command: "unused-bare-name",
  args: `${FIXTURE} ${mode}`,
  ...extra,
});

const run = (mode: string, extra?: Partial<ChannelSpec>) => {
  const events: AgentEvent[] = [];
  // resolvedExe 传 node 本体：夹具是 js 脚本，直接可执行的是 node 而非 .cmd
  const promise = runAcp(spec(mode, extra), "任务文本", (ev) => events.push(ev), undefined, undefined, process.execPath);
  return { events, promise: Promise.race([promise, timeoutFail(mode)]) };
};

function timeoutFail(mode: string): Promise<never> {
  return new Promise((_, reject) => setTimeout(() => reject(new Error(`runAcp(${mode}) 15s 未结算——疑似挂死`)), 15_000));
}

test("acp 全流程：initialize→session/new→prompt→update→request_permission(allow)→done", async () => {
  const { events, promise } = run("ok", { permission: "allow", promptBlocks: true });
  const result = await promise;
  assert.equal(result.ok, true);
  // ContentBlock[] 形态生效（DSH 严格校验要求）
  assert.ok(result.result.includes("@prompt-form:array"), `prompt 形态未回显: ${result.result}`);
  // 消息块累积为 finalText
  assert.ok(result.result.includes("你好，世界"), `finalText 缺消息块: ${result.result}`);
  // 权限应答被夹具回显：allow 策略 → allow_once
  assert.ok(result.result.includes('"outcome":"selected"'), `权限应答未回显: ${result.result}`);
  assert.ok(result.result.includes('"optionId":"allow-once"'), `应选 allow_once: ${result.result}`);
  // 事件流：进度可见且终态 done
  assert.ok(events.some((e) => e.kind === "started"));
  assert.ok(events.some((e) => e.kind === "thinking" && e.arg === "思考中"), "thought 块未映射 thinking");
  assert.ok(events.some((e) => e.kind === "tool" && e.arg === "read_file"));
  assert.ok(events.some((e) => e.kind === "done"));
});

test("acp：reject 策略选 reject_once，回合不挂死", async () => {
  const { promise } = run("perm", { permission: "reject" });
  const result = await promise;
  assert.equal(result.ok, true);
  assert.ok(result.result.includes('"optionId":"reject-once"'), `应选 reject_once: ${result.result}`);
});

test("acp：缺省策略即 reject（不配 permission 也安全）", async () => {
  const { promise } = run("perm");
  const result = await promise;
  assert.equal(result.ok, true);
  assert.ok(result.result.includes('"optionId":"reject-once"'));
});

test("acp：无匹配权限选项回 cancelled，不替用户乱选", async () => {
  const { promise } = run("no-permission-options", { permission: "allow" });
  const result = await promise;
  assert.equal(result.ok, true);
  assert.ok(result.result.includes('"outcome":"cancelled"'), `空选项应回 cancelled: ${result.result}`);
});

test("acp：未知服务端请求回 -32601，回合正常完成", async () => {
  const { promise } = run("unknown-request");
  const result = await promise;
  assert.equal(result.ok, true);
  assert.ok(result.result.includes('"code":-32601'), `未知请求应答 -32601: ${result.result}`);
});

test("acp：promptBlocks 缺省发裸字符串（既有适配器兼容不回归）", async () => {
  const { promise } = run("perm");
  const result = await promise;
  assert.ok(result.result.includes("@prompt-form:string"), `缺省应保持裸字符串: ${result.result}`);
});

test("acp：abort → cancelled 事件，promise 结算", async () => {
  const ac = new AbortController();
  const events: AgentEvent[] = [];
  // silent 模式永不结算——abort 是唯一出口，断言确定性
  const promise = runAcp(spec("silent", { permission: "allow" }), "任务文本", (ev) => events.push(ev), ac.signal, undefined, process.execPath);
  setTimeout(() => ac.abort(), 200);
  const result = await Promise.race([promise, timeoutFail("abort")]);
  assert.equal(result.ok, false);
  assert.ok(events.some((e) => e.kind === "cancelled"));
});

test("pickPermissionOption：allow 只挑 allow_once，allow_always 不代选", () => {
  const opts: AcpPermissionOption[] = [
    { optionId: "always", kind: "allow_always" },
    { optionId: "once", kind: "allow_once" },
  ];
  assert.equal(pickPermissionOption(opts, "allow"), "once");
  // 只有 allow_always 可选时宁可不答（回 cancelled），绝不写持久授权
  assert.equal(pickPermissionOption([{ optionId: "always", kind: "allow_always" }], "allow"), undefined);
  assert.equal(pickPermissionOption([], "allow"), undefined);
});

test("pickPermissionOption：reject 选 reject_once，无则其余 reject_*，再无 undefined", () => {
  assert.equal(pickPermissionOption([{ optionId: "r1", kind: "reject_once" }, { optionId: "ra", kind: "reject_always" }], "reject"), "r1");
  assert.equal(pickPermissionOption([{ optionId: "ra", kind: "reject_always" }], "reject"), "ra");
  assert.equal(pickPermissionOption([{ optionId: "a", kind: "allow_once" }], "reject"), undefined);
});

test("buildSpawn：.cmd 走 cmd /d /s /c 外内双引号 + verbatim（含空格路径实测形态）", () => {
  const sp = buildSpawn("dsh", ["--profile", "acp"], "C:\\Prog With Space\\dsh.cmd");
  assert.equal(sp.verbatim, true);
  assert.equal(sp.argv[0], "/d");
  assert.equal(sp.argv[1], "/s");
  assert.equal(sp.argv[2], "/c");
  // 外层引号包整个命令串、内层引号包 exe——/s 规则剥外留内
  assert.equal(sp.argv[3], `"\"C:\\Prog With Space\\dsh.cmd\" --profile acp"`);
  assert.equal(sp.file, process.env.COMSPEC ?? "cmd.exe");
});

test("buildSpawn：普通 exe 直接 spawn，不做引号包装", () => {
  const sp = buildSpawn("gemini", ["--experimental-acp"], null);
  assert.equal(sp.file, "gemini");
  assert.deepEqual(sp.argv, ["--experimental-acp"]);
  assert.equal(sp.verbatim, false);
});
