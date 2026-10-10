import assert from "node:assert/strict";
import { test } from "node:test";
import { runCli } from "../src/channels/cli.ts";

test("CLI 通道 env 透传：注入的环境变量到达子进程（#67）", async () => {
  // 用**平台各自的 shell** 回显注入变量。
  // 被验证的契约（注入的 env 到达子进程）与平台无关 —— `cliSpawnOpts(env)` 里
  // `{ ...process.env, ...env }` 是跨平台的；而 `src/channels/cli.ts` 套不套
  // cmd.exe 是**按命令形态**决定的（`.cmd` 垫片或 `claude` 才套），不是按平台。
  // 原先写死 cmd.exe 会让 CI 只能在 Windows 上跑这一档。
  // ⚠️ 子命令的 args **不能含空格**：`src/channels/cli.ts` 的 splitArgs 是
  // `args.split(" ")` —— 裸按空格切、不认引号，带引号的参数会被切碎。
  // 故 Linux 分支用 node -e（整个表达式无空格，且 node 会忽略多余的 argv）。
  const isWin = process.platform === "win32";
  const spec = isWin
    ? { command: "cmd.exe", args: "/c echo SD_INJECT_OK=%SD_INJECT_KEY%" }
    : { command: "node", args: "-e console.log(process.env.SD_INJECT_KEY)" };
  const events: string[] = [];
  const result = await runCli(
    spec,
    "unused",
    (ev) => events.push(ev.kind),
    undefined,
    { SD_INJECT_KEY: "sk-test-123" },
  );
  assert.equal(result.ok, true);
  // 契约：注入的**值**到达了子进程（两种 shell 的输出前缀不同，值相同）
  assert.match(result.result, /sk-test-123/);
  assert.ok(events.includes("started"));
});
