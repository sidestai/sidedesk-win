import assert from "node:assert/strict";
import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { closeTargets, main, parseArgs } from "../src/dedup/cli.ts";

const tmp = mkdtempSync(join(tmpdir(), "sd-dedup-cli-"));

function jsonResp(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
}

function row(n: number, title: string): Record<string, unknown> {
  return { number: n, title, body: "", updated_at: "t", html_url: `u${n}`, labels: [] };
}

/** 记录 stdout/stderr 的假终端。 */
function io(fetchImpl?: typeof fetch) {
  const out: string[] = [];
  const err: string[] = [];
  return { out, err, io: { out: (l: string) => out.push(l), err: (l: string) => err.push(l), fetchImpl } };
}

const env: NodeJS.ProcessEnv = { GITHUB_REPOSITORY: "o/r", GH_TOKEN: "t", SD_DEDUP_CACHE: "none" };

test("parseArgs：--key value 与布尔 --flag、子命令与位置参数", () => {
  const p = parseArgs(["check", "--title", "门禁", "extra", "--json", "--top-k=3"]);
  assert.equal(p.command, "check");
  assert.equal(p.flags.get("title"), "门禁");
  assert.equal(p.flags.get("json"), "true");
  assert.equal(p.flags.get("top-k"), "3", "--key=value 形态");
  assert.deepEqual(p.positional, ["extra"]);
});

test("closeTargets：与 close-issues-on-dev-merge.ps1 同一份语义（大小写、多关键字、跨行、反引号）", () => {
  assert.deepEqual(closeTargets("fixes #188"), [188]);
  assert.deepEqual(closeTargets("closes #7，resolves #8"), [7, 8]);
  assert.deepEqual(closeTargets("FIXES #12"), [12]);
  assert.deepEqual(closeTargets("fixes\n#14"), [14]);
  assert.deepEqual(closeTargets("本层 closes：`fixes #188`"), [188]);
  assert.deepEqual(closeTargets("fixes #N"), [], "占位符不算");
  assert.deepEqual(closeTargets("无关键字"), []);
  assert.deepEqual(closeTargets("fixes #9 修复 #9"), [9], "重复只算一次");
});

test("无子命令：打印用法并返回 2", async () => {
  const t = io();
  assert.equal(await main([], env, t.io), 2);
  assert.match(t.out.join("\n"), /用法/);
});

test("缺 token/repo：用法错误（2），而不是看起来通过了", async () => {
  const t = io();
  assert.equal(await main(["scan"], {}, t.io), 2);
  assert.match(t.err.join("\n"), /GH_TOKEN/);
});

test("check：正例输出相似项表；无关则不列", async () => {
  const impl = (async () =>
    jsonResp([
      row(1, "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠，Linux 下被误扫"),
      row(2, "DeskClock 指针在深色主题下对比度不足"),
    ])) as unknown as typeof fetch;
  const t = io(impl);
  const code = await main(["check", "--title", "门禁脚本路径排除正则跨平台失效：多个脚本硬编码反斜杠，Linux 下被误扫"], env, t.io);
  assert.equal(code, 0);
  const text = t.out.join("\n");
  assert.match(text, /#1/);
  assert.ok(!text.includes("#2"), "无关项不列出");
  assert.match(text, /判据：余弦相似度/);
});

test("check：--json 输出结构化结果（供宿主/脚本消费）", async () => {
  const impl = (async () => jsonResp([row(1, "同一句话当作标题")])) as unknown as typeof fetch;
  const t = io(impl);
  await main(["check", "--title", "同一句话当作标题", "--json"], env, t.io);
  const parsed = JSON.parse(t.out.join("\n")) as { matches: Array<{ number: number; score: number }>; embedderId: string };
  assert.equal(parsed.matches[0]!.number, 1);
  assert.match(parsed.embedderId, /^local-ngram-hash/);
});

test("comment --dry-run：只打印评论体，不发请求", async () => {
  const impl = (async (url: string | URL | Request, init?: RequestInit) => {
    assert.ok((init?.method ?? "GET") === "GET", "dry-run 不得发起写请求");
    assert.ok(!String(url).includes("/comments"), "dry-run 不该去查已有评论");
    return jsonResp([row(7, "同一句话当作标题"), row(8, "同一句话当作标题")]);
  }) as unknown as typeof fetch;
  const t = io(impl);
  const code = await main(["comment", "--number", "7", "--dry-run"], env, t.io);
  assert.equal(code, 0);
  assert.match(t.out.join("\n"), /<!-- issue-dedup -->/);
});

test("comment：把结果写进 issue 评论并报出动作", async () => {
  const impl = (async (url: string | URL | Request, init?: RequestInit) => {
    const u = String(url);
    if (u.includes("/comments")) {
      if (u.includes("page=")) return jsonResp([]);
      assert.equal(init?.method, "POST");
      return jsonResp({ id: 555 });
    }
    return jsonResp([row(7, "同一句话当作标题"), row(8, "同一句话当作标题")]);
  }) as unknown as typeof fetch;
  const t = io(impl);
  const code = await main(["comment", "--number", "7"], env, t.io);
  assert.equal(code, 0);
  assert.match(t.out.join("\n"), /评论已创建/);
});

test("gate：无关闭关键字 → 通过并说明跳过的原因", async () => {
  const file = join(tmp, "pr.md");
  writeFileSync(file, "这次只改文档，没关联 issue", "utf8");
  const t = io();
  assert.equal(await main(["gate", "--text-file", file], env, t.io), 0);
  assert.match(t.out.join("\n"), /未声明关闭任何 issue/);
});

test("gate：发现重复档命中 → 退出码 1 并列出配对", async () => {
  const impl = (async () =>
    jsonResp([row(7, "同一句话当作标题"), row(9, "同一句话当作标题")])) as unknown as typeof fetch;
  const t = io(impl);
  const code = await main(["gate", "--issues", "7,9"], env, t.io);
  assert.equal(code, 1);
  const text = t.out.join("\n");
  assert.match(text, /查重门禁/);
  assert.match(text, /#7 ≈ #9/);
});

test("gate：语料/后端不可用 → 放行（fail-open）并打印原因，绝不静默", async () => {
  const impl = (async () => new Response("rate limited", { status: 403 })) as unknown as typeof fetch;
  const t = io(impl);
  const code = await main(["gate", "--issues", "7"], env, t.io);
  assert.equal(code, 0, "外网抖动不该拦住所有人的合并");
  assert.match(t.err.join("\n"), /已跳过/);
  assert.match(t.err.join("\n"), /未被拦截/);
});
