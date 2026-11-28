/**
 * 会话管理器（#363）：gateway 侧会话的唯一在飞记账处（与 ModuleRuntimePool 同职责、不同进程边界）。
 * - 事件全量落 log（SSE 重连回放用），游标按连接独立；
 * - busy 闸：同一会话串行受理 prompt（引擎 stdin 本就是串行协议，并发写帧会交错破坏 JSONL 帧界）；
 * - 终态记账：done/failed/cancelled 复位 busy——适配器契约保证每回合恰好一个（sessions/types.ts）。
 */
import { randomUUID } from "node:crypto";
import { AGENTS, findAgent, isInstalled } from "../registry.ts";
import { createAcpSession } from "./acp.ts";
import { createClaudeSession } from "./claude.ts";
import { createOpencodeSession } from "./opencode.ts";
import { createPiSession } from "./pi.ts";
import { resolveSessionArgs } from "./resume.ts";
import type { SessionAdapter, SessionEvent, SessionSpec } from "./types.ts";

export interface Session {
  id: string;
  engine: string;
  engineSessionId?: string;
  events: SessionEvent[];
  waiters: Array<() => void>;
  adapter: SessionAdapter;
  busy: boolean;
  disposed: boolean;
  createdAt: number;
}

/** 创建会话的结果：ok=false 时 error 为结构化原因码（宿主映射人话）。 */
export type CreateResult =
  | { ok: true; session: Session }
  | { ok: false; error: "unknown_engine" | "engine_not_installed" | "no_session_support" | "resume_unsupported" };

const sessions = new Map<string, Session>();

/** 适配器工厂表：SessionSpec.kind → 构造器（#363 批 2 挂 pi-rpc / opencode-http；批 3 挂 acp）。 */
function createAdapter(spec: SessionSpec, cwd?: string): SessionAdapter {
  switch (spec.kind) {
    case "claude-stream-json":
      return createClaudeSession(spec, cwd);
    case "pi-rpc":
      return createPiSession(spec, cwd);
    case "opencode-http":
      return createOpencodeSession(spec, cwd);
    case "acp":
      return createAcpSession(spec, cwd);
  }
}

export function createSession(engine: string, cwd?: string, resumeId?: string): CreateResult {
  const agent = findAgent(engine);
  if (agent === undefined) return { ok: false, error: "unknown_engine" };
  if (agent.session === undefined) return { ok: false, error: "no_session_support" };
  if (!isInstalled(agent)) return { ok: false, error: "engine_not_installed" };
  // 恢复参数只在注册表声明处解析（sessions/resume.ts）：没声明的引擎宁可不做，也不假装恢复
  const args = resolveSessionArgs(agent.session, resumeId);
  if (args === null) return { ok: false, error: "resume_unsupported" };
  const session: Session = {
    id: randomUUID(),
    engine,
    events: [],
    waiters: [],
    adapter: createAdapter({ ...agent.session, args }, cwd),
    busy: false,
    disposed: false,
    createdAt: Date.now(),
  };
  sessions.set(session.id, session);
  session.adapter.start((ev) => pushEvent(session, ev));
  return { ok: true, session };
}

export function getSession(id: string): Session | undefined {
  const s = sessions.get(id);
  return s !== undefined && !s.disposed ? s : undefined;
}

/** 受理一轮输入；会话不存在/已释放/进行中返回 false（调用方映 404/409）。 */
export function promptSession(id: string, text: string): "ok" | "not_found" | "busy" {
  const s = getSession(id);
  if (s === undefined) return "not_found";
  if (s.busy) return "busy";
  s.busy = true;
  s.adapter.prompt(text);
  return "ok";
}

/** 释放会话（幂等）：终态 cancelled 由适配器上抛，落 log 后 SSE 泵自然收束。 */
export function disposeSession(id: string): boolean {
  const s = sessions.get(id);
  if (s === undefined || s.disposed) return false;
  s.disposed = true;
  s.adapter.dispose();
  wake(s);
  return true;
}

/** 应答权限请求（批 3 权限确认交互）：会话不存在返回 false（调用方映 404）。 */
export function respondPermission(id: string, requestId: string, optionId: string | null): boolean {
  const s = getSession(id);
  if (s === undefined) return false;
  s.adapter.respondPermission(requestId, optionId);
  return true;
}

/** 列出全部存活会话（GET /sessions 用，会话列表/恢复 UI 数据源）。 */
export function listSessions(): Array<{
  id: string; engine: string; engineSessionId?: string; createdAt: number; busy: boolean;
}> {
  return [...sessions.values()]
    .filter((s) => !s.disposed)
    .map((s) => ({ id: s.id, engine: s.engine, engineSessionId: s.engineSessionId, createdAt: s.createdAt, busy: s.busy }));
}

function pushEvent(s: Session, ev: SessionEvent): void {
  if (ev.kind === "session_init" && ev.arg !== undefined) s.engineSessionId = ev.arg;
  s.events.push(ev);
  if (ev.kind === "done" || ev.kind === "failed" || ev.kind === "cancelled") s.busy = false;
  wake(s);
}

function wake(s: Session): void {
  const ws = s.waiters;
  s.waiters = [];
  for (const w of ws) w();
}

/**
 * 已安装且声明了会话通道的引擎（/health 扩展字段，宿主引擎选择器数据源；表序即展示序）。
 * resume（#592）：该引擎是否声明了恢复参数——宿主据此决定「恢复历史会话」入口是否可用
 * （不可用的引擎不显示入口，避免「点了没反应」）。
 */
export function sessionEngines(): Array<{ id: string; displayName: string; resume: boolean }> {
  return AGENTS.filter((a) => a.session !== undefined && isInstalled(a))
    .map((a) => ({ id: a.id, displayName: a.displayName, resume: a.session?.resumeArgs !== undefined }));
}
