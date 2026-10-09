import type { AgentEvent } from "./channels/cli.ts";

/**
 * 一次性任务的**生命周期**（#435）：事件入列、终态、取消通道——从 server.ts 抽出成独立模块，
 * 使取消语义（幂等、终帧、abort 信号）可被纯单测覆盖（server.ts 顶层即起服，不可 import 测试）。
 */
export interface Job {
  id: string;
  events: AgentEvent[];
  cursor: number; // 已广播到的事件数（SSE 游标）
  done: boolean;
  result: { ok: boolean; result: string; seconds: number } | null;
  waiters: Array<() => void>;
  abort: AbortController; // 取消通道（#435：DELETE /jobs/:id 触发；信号送进通道实现杀子进程）
  cancelled?: boolean;
}

/** 新建任务：abort 控制器随任务创建（取消与执行存在竞态，信号必须始终可得）。 */
export function newJob(id: string): Job {
  return { id, events: [], cursor: 0, done: false, result: null, waiters: [], abort: new AbortController() };
}

/** 追加事件；已终态（含取消）不再入列（#435：取消后的迟到增量直接丢弃）。 */
export function pushEvent(job: Job, ev: AgentEvent): void {
  if (job.done) return;
  job.events.push(ev);
  wake(job);
}

/** 落终态；幂等（#435：取消先落 cancelled 终态，通道返回后的 complete 不得覆盖）。 */
export function complete(job: Job, result: { ok: boolean; result: string; seconds: number }): void {
  if (job.done) return;
  job.result = result;
  job.done = true;
  wake(job);
}

/** 取消任务（#435）：中止通道信号 → 推 cancelled 终帧（SSE 订阅方收到后关流）→ 落失败终态。幂等。 */
export function cancelJob(job: Job): boolean {
  if (job.done || job.cancelled) return false;
  job.cancelled = true;
  job.abort.abort();
  pushEvent(job, { kind: "cancelled" });
  complete(job, { ok: false, result: "", seconds: 0 });
  return true;
}

/** 唤醒全部等待的 SSE 泵（事件入列/终态后调用）。 */
export function wake(job: Job): void {
  const ws = job.waiters;
  job.waiters = [];
  for (const w of ws) w();
}
