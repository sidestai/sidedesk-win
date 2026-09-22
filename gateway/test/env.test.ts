import assert from "node:assert/strict";
import { test } from "node:test";
import { runCli } from "../src/channels/cli.ts";

test("CLI 通道 env 透传：注入的环境变量到达子进程（#67）", async () => {
  // 用 cmd /c echo 回显注入变量（本仓库仅面向 Windows）
  const events: string[] = [];
  const result = await runCli(
    { command: "cmd.exe", args: "/c echo SD_INJECT_OK=%SD_INJECT_KEY%" },
    "unused",
    (ev) => events.push(ev.kind),
    undefined,
    { SD_INJECT_KEY: "sk-test-123" },
  );
  assert.equal(result.ok, true);
  assert.match(result.result, /SD_INJECT_OK=sk-test-123/);
  assert.ok(events.includes("started"));
});
