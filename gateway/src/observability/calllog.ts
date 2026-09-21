import { appendFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";

/**
 * LLM 调用参数记录（#69）：每次调用的**完整参数 + 用量 + 延迟**落 JSONL，便于复盘与调参。
 * 文件：%LocalAppData%\SideDesk\Logs\gateway-llm.jsonl（SD_LOG_DIR 覆盖，测试用）；
 * 同时保留进程内环形缓冲（最近 100 条），经 GET /llm-calls 供宿主查看。
 * 记录写失败绝不影响调用（best-effort）。
 */

export interface LlmCallRecord {
  ts: string;
  scene: "classify" | "chat";
  provider: string;
  model: string;
  params: { temperature: number; top_p: number; max_tokens: number; reasoning_effort: string };
  promptChars: number;
  answerChars: number;
  ms: number;
  ok: boolean;
  /** 备注（如 cache-hit：命中本地分类缓存，未发起调用） */
  note?: string;
  /** 服务端返回的 token 用量（可用时） */
  usage?: { prompt_tokens?: number; completion_tokens?: number; total_tokens?: number };
  error?: string;
}

const RING_SIZE = 100;
const ring: LlmCallRecord[] = [];

export function logDir(): string {
  const override = process.env["SD_LOG_DIR"];
  if (override !== undefined && override.length > 0) return override;
  const localAppData = process.env["LOCALAPPDATA"] ?? process.env["USERPROFILE"] ?? ".";
  return join(localAppData, "SideDesk", "Logs");
}

/** 记录一次调用：环形缓冲 + JSONL 追加（失败静默）。 */
export function recordLlmCall(entry: Omit<LlmCallRecord, "ts">): LlmCallRecord {
  const record: LlmCallRecord = { ts: new Date().toISOString(), ...entry };
  ring.push(record);
  if (ring.length > RING_SIZE) ring.shift();
  try {
    const dir = logDir();
    mkdirSync(dir, { recursive: true });
    appendFileSync(join(dir, "gateway-llm.jsonl"), JSON.stringify(record) + "\n", "utf8");
  } catch {
    /* 记录失败不影响调用 */
  }
  return record;
}

/** 最近 N 条调用记录（新→旧）。 */
export function recentCalls(n = 20): LlmCallRecord[] {
  return ring.slice(-n).reverse();
}

/** 测试/诊断用：清空环形缓冲。 */
export function clearRecent(): void {
  ring.length = 0;
}
