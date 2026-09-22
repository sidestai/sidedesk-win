// 路由分支真机矩阵（#69）：JEV / OpenJev / LLM / 正则 四级的真实 HTTP 链路验证
// 用法：node test-routing-matrix.mjs
// 自带 stub：JEV（/decide 契约）与 OpenJev（/v1/systemone 契约）各一个本地服务
import { createServer } from "node:http";
import { spawn } from "node:child_process";

const SIDECAR_PORT = 19720;
const JEV_PORT = 4319;
const OPENJEV_PORT = 4320;
const wait = (ms) => new Promise((r) => setTimeout(r, ms));

let jevMode = "ok"; // ok | lowconf | garbage
let openjevMode = "ok"; // ok | lowconf | garbage

// ---- stub JEV（/decide 契约） ----
const jevServer = createServer((req, res) => {
  let body = "";
  req.on("data", (c) => (body += c));
  req.on("end", () => {
    if (jevMode === "garbage") {
      res.writeHead(200, { "Content-Type": "application/json" });
      res.end(JSON.stringify({ nope: true }));
      return;
    }
    const agent = /修复|bug|重构|实现/.test(body);
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ choice: agent ? "agent" : "chat", probability: jevMode === "lowconf" ? 0.3 : 0.95 }));
  });
});
await new Promise((r) => jevServer.listen(JEV_PORT, "127.0.0.1", r));

// ---- stub OpenJev（/v1/systemone 契约） ----
const openjevServer = createServer((req, res) => {
  let body = "";
  req.on("data", (c) => (body += c));
  req.on("end", () => {
    if (openjevMode === "garbage") {
      res.writeHead(200, { "Content-Type": "application/json" });
      res.end(JSON.stringify({ unexpected: "shape" }));
      return;
    }
    const agent = /修复|bug|重构|实现/.test(body);
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({
      model: "openjev-stub",
      answers: openjevMode === "lowconf"
        ? [{ id: "route", probabilities: [0.5, 0.5] }] // 均匀分布 → 香农置信 0
        : [{ id: "route", choice: agent ? "agent" : "chat", confidence: 0.93 }],
      usage: { total_tokens: 12 },
    }));
  });
});
await new Promise((r) => openjevServer.listen(OPENJEV_PORT, "127.0.0.1", r));
console.log(`[stub] JEV @ ${JEV_PORT} / OpenJev @ ${OPENJEV_PORT}`);

const results = [];
async function runCase(name, env, text, chat, expectSource, expectMode) {
  const srv = spawn(process.execPath, ["src/server.ts", "--port", String(SIDECAR_PORT)], {
    env: { ...process.env, ...env },
    stdio: "ignore",
  });
  await wait(2200);
  try {
    const head = await (await fetch(`http://127.0.0.1:${SIDECAR_PORT}/dispatch`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ text, chat }),
    })).json();
    const src = head.classify?.source;
    const ok = src === expectSource && head.mode === expectMode;
    results.push(ok);
    console.log(`${ok ? "✅" : "❌"} ${name.padEnd(32)} source=${String(src).padEnd(8)} mode=${head.mode}  (期望 ${expectSource}/${expectMode})`);
  } catch (e) {
    results.push(false);
    console.log(`❌ ${name.padEnd(32)} 异常: ${e.message}`);
  } finally {
    srv.kill();
    await wait(400);
  }
}

const jevEnv = { JEV_ENDPOINT: `http://127.0.0.1:${JEV_PORT}` };
const openjevEnv = { OPENJEV_ENDPOINT: `http://127.0.0.1:${OPENJEV_PORT}` };
const fakeOpenAi = { provider: "openai", apiKey: "sk-fake" }; // 仅用于打开 JEV 门控

console.log("\n=== ① JEV（官方，门控开启）===");
jevMode = "ok";
await runCase("① JEV 命中 → agent", jevEnv, "任务 修复登录bug", fakeOpenAi, "jev", "agent");
await runCase("① JEV 命中 → chat", jevEnv, "任务 什么是 RAG", fakeOpenAi, "jev", "chat");
jevMode = "lowconf";
await runCase("① JEV 低置信 → 降级", jevEnv, "任务 修复登录bug", fakeOpenAi, "regex", "agent");
jevMode = "garbage";
await runCase("① JEV 响应不合约 → 降级", jevEnv, "任务 什么是 RAG", fakeOpenAi, "regex", "chat");

console.log("\n=== ② JEV 门控（无 codex / 非 openai 不启用）===");
jevMode = "ok";
await runCase("② 门控关 → 不用 JEV", jevEnv, "任务 修复登录bug", null, "regex", "agent");

console.log("\n=== ③ OpenJev（开源线路兼容实现）===");
openjevMode = "ok";
await runCase("③ OpenJev 命中 → agent", openjevEnv, "任务 修复登录bug", null, "openjev", "agent");
await runCase("③ OpenJev 命中 → chat", openjevEnv, "任务 什么是 RAG", null, "openjev", "chat");
openjevMode = "lowconf";
await runCase("③ OpenJev 低置信 → 降级", openjevEnv, "任务 修复登录bug", null, "regex", "agent");
openjevMode = "garbage";
await runCase("③ OpenJev 响应不合约 → 降级", openjevEnv, "任务 什么是 RAG", null, "regex", "chat");
openjevMode = "ok";
await runCase("③ OpenJev 端点不可达 → 降级", { OPENJEV_ENDPOINT: "http://127.0.0.1:4399" }, "任务 修复登录bug", null, "regex", "agent");

console.log("\n=== ④ 正则兜底（无 JEV / 无 OpenJev / 无 LLM 凭据）===");
await runCase("④ 动作词 → agent", {}, "任务 修复登录bug", null, "regex", "agent");
await runCase("④ 问句 → chat", {}, "任务 什么是 RAG", null, "regex", "chat");
await runCase("④ 无信号 → chat 默认", {}, "任务 嗯", null, "regex", "chat");

console.log("\n=== 矩阵汇总 ===");
const pass = results.filter(Boolean).length;
console.log(`${pass}/${results.length} 通过`);
jevServer.close();
openjevServer.close();
process.exit(pass === results.length ? 0 : 1);
