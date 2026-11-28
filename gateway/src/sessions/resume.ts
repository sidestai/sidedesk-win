/**
 * 会话恢复参数解析（#592）：把注册表声明的 `resumeArgs` 模板按恢复 id 展开成实际启动参数。
 *
 * 为什么单独成模块并做成纯函数：**引擎差异只允许有一处声明**（`registry.ts` 的 SessionSpec），
 * 适配器里再写一遍就是两份真相；而「拿哪个 id、拼成什么形态」是恢复语义的核心判据，
 * 正是那种「写坏看不出来」（表现恰好是「这个引擎不支持恢复」）的地方，必须能被夹具证伪。
 */
import type { SessionSpec } from "./types.ts";

/**
 * 解析本次会话的启动参数。
 *
 * @param spec 注册表里的会话通道声明
 * @param resumeId 引擎侧会话 id（`session_init` 事件里拿到的那个）；空/未给 = 开新会话
 * @returns 实际参数字符串；**null = 该引擎不支持恢复**（调用方映 `resume_unsupported`）
 */
export function resolveSessionArgs(spec: SessionSpec, resumeId?: string): string | null {
  const base = spec.args ?? "";
  const wantResume = typeof resumeId === "string" && resumeId.length > 0;
  if (!wantResume) return base;
  const template = spec.resumeArgs;
  if (template === undefined || template.length === 0) return null;
  // 占位符可能出现多次：一律替换（split/join 不用正则，避免 id 里的 $& 之类被当替换模式）
  const extra = template.split("{id}").join(resumeId);
  return base.length === 0 ? extra : `${base} ${extra}`;
}
