using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services.AgentGateway;

/// <summary>
/// 交互会话客户端（#363）：/sessions 多轮会话 API，与 /dispatch 一次性任务并存。
/// 会话生命周期：CreateSessionAsync（引擎探测失败给出结构化原因）→ PromptAsync（串行受理，
/// 409 = 上一回合未完）→ SubscribeEventsAsync（SSE 回放+实时，直到 ct 取消或会话终态）→ DisposeSessionAsync。
/// 事件 kind 白名单来自 GatewayContract.SessionEventKinds（TS 侧生成，ADR-0013 单源）。
/// </summary>
public static partial class AgentGatewayClient
{
    /// <summary>会话事件（与 gateway/src/sessions/types.ts 的 SessionEvent 一一对应）。</summary>
    public sealed record SessionEvent(string Kind, string? Arg, double? Seconds, int Turns = 0,
        List<PermissionOptionInfo>? Options = null, string? RequestId = null);

    /// <summary>权限选项（permission_request 事件的 Options 清单元素）。</summary>
    public sealed record PermissionOptionInfo(string? OptionId, string? Kind, string? Name);

    /// <summary>会话创建结果：失败时 Error 为边车结构化原因码（unknown_engine / no_session_support / engine_not_installed）。</summary>
    public sealed record CreateSessionResult(bool Ok, string? SessionId, string? Error);

    /// <summary>支持交互会话的引擎（/health 的 sessionEngines 字段，引擎选择器数据源）。
    /// <paramref name="Resume"/>（#592）：该引擎是否支持恢复历史会话——宿主据此决定恢复入口是否可用。</summary>
    public sealed record SessionEngineInfo(string Id, string DisplayName, bool Resume = false);

    /// <summary>会话列表条目（GET /sessions，批 3 会话恢复 UI 数据源）。</summary>
    public sealed record SessionListInfo(string Id, string Engine, string? EngineSessionId, long CreatedAt, bool Busy);

    /// <summary>探测已安装且支持会话的引擎；边车不可用返回 null（与 EnsureSidecarAsync 分工：只读探测不拉起）。</summary>
    public static async Task<List<SessionEngineInfo>?> GetSessionEnginesAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await EnsureSidecarAsync()) return null;
            using var resp = await Http.GetAsync("/health", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var list = new List<SessionEngineInfo>();
            if (doc.RootElement.TryGetProperty("sessionEngines", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in arr.EnumerateArray())
                {
                    // {id, displayName} 对象形态；容错纯字符串元素（旧边车）
                    if (e.ValueKind == JsonValueKind.Object
                        && e.TryGetProperty("id", out var idProp) && idProp.GetString() is { Length: > 0 } id)
                    {
                        var name = e.TryGetProperty("displayName", out var n) ? n.GetString() : null;
                        var resume = e.TryGetProperty("resume", out var rs) && rs.ValueKind == JsonValueKind.True;
                        list.Add(new SessionEngineInfo(id, string.IsNullOrEmpty(name) ? id : name!, resume));
                    }
                    else if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } sid)
                    {
                        list.Add(new SessionEngineInfo(sid, sid));
                    }
                }
            }
            return list;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] sessionEngines 探测失败: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 创建会话（引擎进程即刻拉起，session_init/失败经事件流到达）。
    /// <paramref name="resumeId"/>=引擎侧会话 id（session_init 事件里拿到的那个）时**恢复**该会话；
    /// 引擎未声明恢复能力则返回原因码 <c>resume_unsupported</c>（边界上不假装恢复）。
    /// </summary>
    public static async Task<CreateSessionResult> CreateSessionAsync(string engine, string? resumeId = null, CancellationToken ct = default)
    {
        try
        {
            if (!await EnsureSidecarAsync()) return new CreateSessionResult(false, null, "gateway_unavailable");
            var payload = new Dictionary<string, object?> { ["engine"] = engine };
            if (!string.IsNullOrWhiteSpace(resumeId)) payload["resume"] = resumeId;
            using var content = new StringContent(
                JsonSerializer.Serialize(payload),
                Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync("/sessions", content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (!resp.IsSuccessStatusCode)
            {
                var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "unknown";
                return new CreateSessionResult(false, null, err);
            }
            return new CreateSessionResult(true, doc.RootElement.GetProperty("sessionId").GetString(), null);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话创建失败: " + ex.Message);
            return new CreateSessionResult(false, null, ex.Message);
        }
    }

    /// <summary>送一轮输入；false = 会话不存在或上一回合未完（409）。事件经 SubscribeEventsAsync 回流。</summary>
    public static async Task<bool> PromptSessionAsync(string sessionId, string text, CancellationToken ct = default)
    {
        try
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["text"] = text }),
                Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync($"/sessions/{sessionId}/prompt", content, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话 prompt 失败: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 订阅会话事件流（SSE 回放+实时）：onEvent 按到达序回调，直到 ct 取消、会话终态关流或边车断连。
    /// 返回 false = 会话不存在/订阅失败（调用方映射人话）；正常收束返回 true。
    /// 终态记账与 DispatchAsync 同一课：流结束没收到终态不算成功（边车半路死亡），由调用方按最后事件判定。
    /// </summary>
    public static async Task<bool> SubscribeSessionEventsAsync(string sessionId, Action<SessionEvent> onEvent,
        CancellationToken ct = default)
    {
        try
        {
            using var sse = await Http.GetAsync($"/sessions/{sessionId}/events",
                HttpCompletionOption.ResponseHeadersRead, ct);
            if (!sse.IsSuccessStatusCode) return false;
            using var stream = await sse.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (true)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                var ev = ParseSessionEventLine(line);
                if (ev != null) onEvent(ev);
            }
            return true;
        }
        catch (OperationCanceledException) { return true; } // 静默: 对话框关闭即取消订阅，正常路径
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话事件流中断: " + ex.Message);
            return false;
        }
    }

    /// <summary>释放会话（对话框关闭/换引擎时调用；幂等，失败仅记日志）。</summary>
    public static async Task DisposeSessionAsync(string sessionId)
    {
        try
        {
            using var resp = await Http.DeleteAsync($"/sessions/{sessionId}");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话释放失败（忽略）: " + ex.Message);
        }
    }

    /// <summary>应答权限请求（批 3 权限确认交互）；optionId=null 表示用户取消。失败仅记日志（信任适配器侧幂等）。</summary>
    public static async Task RespondPermissionAsync(string sessionId, string requestId, string? optionId)
    {
        try
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["requestId"] = requestId, ["optionId"] = optionId }),
                Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync($"/sessions/{sessionId}/permission", content);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 权限应答失败（忽略）: " + ex.Message);
        }
    }

    /// <summary>获取会话列表（批 3 会话恢复 UI）；边车不可用返回 null。</summary>
    public static async Task<List<SessionListInfo>?> ListSessionsAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await EnsureSidecarAsync()) return null;
            using var resp = await Http.GetAsync("/sessions", ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var list = new List<SessionListInfo>();
            if (doc.RootElement.TryGetProperty("sessions", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in arr.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var id = e.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                    var engine = e.TryGetProperty("engine", out var engProp) ? engProp.GetString() : null;
                    if (id == null || engine == null) continue;
                    list.Add(new SessionListInfo(id, engine,
                        e.TryGetProperty("engineSessionId", out var es) ? es.GetString() : null,
                        e.TryGetProperty("createdAt", out var ca) && ca.TryGetInt64(out var cat) ? cat : 0,
                        e.TryGetProperty("busy", out var b) && b.GetBoolean()));
                }
            }
            return list;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话列表查询失败: " + ex.Message);
            return null;
        }
    }

    /// <summary>SSE 行 → 会话事件（internal 供单测；非事件行/未知 kind 返回 null）。</summary>
    internal static SessionEvent? ParseSessionEventLine(string line)
    {
        if (!line.StartsWith(GatewayContract.SseDataPrefix)) return null;
        var payload = line[GatewayContract.SseDataPrefix.Length..].Trim();
        try
        {
            var e = JsonDocument.Parse(payload).RootElement;
            var kind = e.TryGetProperty("kind", out var k) ? k.GetString() : null;
            if (kind == null || !GatewayContract.SessionEventKinds.Contains(kind)) return null;
            return new SessionEvent(kind,
                e.TryGetProperty("arg", out var a) ? a.GetString() : null,
                e.TryGetProperty("seconds", out var s) && s.TryGetDouble(out var sec) ? sec : null,
                e.TryGetProperty("turns", out var t) && t.TryGetInt32(out var tn) ? tn : 0,
                ParsePermissionOptions(e),
                e.TryGetProperty("requestId", out var rid) ? rid.GetString() : null);
        }
        catch { return null; } // 静默: 非 permission_request 或字段缺失，返回 null 由调用方降级
    }

    /// <summary>解析 permission_request 的 options[] 清单；非数组/缺失返回 null。</summary>
    private static List<PermissionOptionInfo>? ParsePermissionOptions(JsonElement e)
    {
        if (!e.TryGetProperty("options", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<PermissionOptionInfo>();
        foreach (var o in arr.EnumerateArray())
        {
            if (o.ValueKind != JsonValueKind.Object) continue;
            list.Add(new PermissionOptionInfo(
                o.TryGetProperty("optionId", out var oid) ? oid.GetString() : null,
                o.TryGetProperty("kind", out var knd) ? knd.GetString() : null,
                o.TryGetProperty("name", out var nm) ? nm.GetString() : null));
        }
        return list.Count > 0 ? list : null;
    }
}
