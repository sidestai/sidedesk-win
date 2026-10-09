import assert from "node:assert/strict";
import { test } from "node:test";
import { cancelJob, complete, newJob, pushEvent } from "../src/jobs.ts";

test("取消任务：置 cancelled、推 cancelled 终帧、落失败终态、幂等", () => {
  const job = newJob("j1");
  assert.equal(cancelJob(job), true);
  assert.equal(job.cancelled, true);
  assert.equal(job.done, true);
  assert.equal(job.events.at(-1)?.kind, "cancelled");
  assert.equal(job.result?.ok, false);
  assert.equal(cancelJob(job), false); // 已完成/已取消 → 幂等回 false
});

test("取消中止通道信号（杀子进程的入口）", () => {
  const job = newJob("j2");
  let aborted = false;
  job.abort.signal.addEventListener("abort", () => { aborted = true; });
  cancelJob(job);
  assert.equal(aborted, true);
});

test("complete 幂等：取消后通道返回不改写终态", () => {
  const job = newJob("j3");
  cancelJob(job);
  complete(job, { ok: true, result: "迟到的成功", seconds: 3 });
  assert.equal(job.result?.ok, false); // 未被覆盖
  assert.equal(job.result?.seconds, 0);
});

test("终态后 pushEvent 不再入列", () => {
  const job = newJob("j4");
  complete(job, { ok: true, result: "", seconds: 0 });
  const before = job.events.length;
  pushEvent(job, { kind: "thinking", arg: "迟到增量" });
  assert.equal(job.events.length, before);
});

test("唤醒等待方：事件入列与终态都触发 waiters", () => {
  const job = newJob("j5");
  let woken = 0;
  job.waiters.push(() => { woken++; });
  pushEvent(job, { kind: "started" });
  assert.equal(woken, 1);
  job.waiters.push(() => { woken++; });
  complete(job, { ok: true, result: "", seconds: 0 });
  assert.equal(woken, 2);
});
