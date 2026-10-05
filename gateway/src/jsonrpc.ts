/**
 * ndjson JSON-RPC 2.0 帧构造与解析（ACP 与 MCP stdio 共用；纯函数可测）。
 * ACP（agentclientprotocol.com）与 MCP stdio 传输均为换行分隔 JSON。
 */

export interface RpcMessage {
  kind: "response" | "request" | "notification";
  id?: number;
  method?: string;
  params?: unknown;
  result?: unknown;
  error?: { code: number; message: string };
}

export function buildRequest(id: number, method: string, params?: unknown): string {
  return JSON.stringify({ jsonrpc: "2.0", id, method, params: params ?? {} });
}

export function buildNotification(method: string, params?: unknown): string {
  return JSON.stringify({ jsonrpc: "2.0", method, params: params ?? {} });
}

/** 服务端→客户端请求的应答帧（#175：session/request_permission 等必须应答，否则 agent 挂死整回合）。 */
export function buildResponse(id: number, result?: unknown, error?: { code: number; message: string }): string {
  if (error !== undefined) return JSON.stringify({ jsonrpc: "2.0", id, error });
  return JSON.stringify({ jsonrpc: "2.0", id, result: result ?? {} });
}

/** 解析一行：空行/非 JSON/非对象返回 null（对 npm 提示等噪声容忍）。 */
export function parseLine(line: string): RpcMessage | null {
  const t = (line ?? "").trim();
  if (t.length === 0) return null;
  let root: Record<string, unknown>;
  try {
    const parsed: unknown = JSON.parse(t);
    if (typeof parsed !== "object" || parsed === null || Array.isArray(parsed)) return null;
    root = parsed as Record<string, unknown>;
  } catch {
    return null;
  }
  const hasMethod = typeof root["method"] === "string";
  const hasId = typeof root["id"] === "number";
  if (hasMethod && hasId) return { kind: "request", id: root["id"] as number, method: root["method"] as string, params: root["params"] };
  if (hasMethod) return { kind: "notification", method: root["method"] as string, params: root["params"] };
  if (hasId) {
    return {
      kind: "response",
      id: root["id"] as number,
      result: root["result"],
      error: root["error"] as { code: number; message: string } | undefined,
    };
  }
  return null;
}
