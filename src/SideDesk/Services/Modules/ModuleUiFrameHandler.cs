using System;
using System.Text.Json;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// `ui.open` / `ui.close` 帧的处理（#774，协议见 docs/module-window-protocol.md）。
///
/// <para>**为什么单独成类**：`ModuleSidecarHost` 是冻结巨类（ADR-0011，行数只减不增），
/// 而这段是完整职责（params 解析 → 交 UI 接缝 → 终态写回），把 80 行塞进去会让棘轮变红。
/// 抽出来的代价只是一次调用——判定逻辑一行没动。</para>
///
/// <para>**恰好一个终态**（协议 §一 硬规则 1）：成功写 `result`，失败写 `error`，没有第三种。
/// 处理器抛异常也归成 4203 终态，绝不静默丢弃——丢弃会让模块的 pending 永远挂着，
/// 而模块侧没有任何办法自愈。</para>
/// </summary>
internal static class ModuleUiFrameHandler
{
    /// <summary>
    /// 给模块发一帧**通知**（无 id，如 `ui.lifecycle`）。非 Ready / 进程已退时静默丢弃。
    ///
    /// <para>为什么静默而不是抛：关窗可能晚于边车撤退（关窗 → 发 closed → 撤退，顺序由窗口掌控），
    /// 往已关的 stdin 写会抛 IOException——那不是调用方该处理的错误，记日志即可。</para>
    /// </summary>
    public static void Notify(bool ready, Action<object> writeFrame, string method, object? parameters)
    {
        if (!ready) return;
        try { writeFrame(new { jsonrpc = "2.0", method, @params = parameters }); }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("Modules", $"[sidecar] 通知 {method} 写入失败（进程可能已退）：{ex.Message}");
        }
    }

    /// <summary>
    /// 处理一帧 `ui.*` 请求。
    /// </summary>
    /// <param name="moduleId">发起模块（来自握手，不信任帧内容）。</param>
    /// <param name="method">`ui.open` 或 `ui.close`。</param>
    /// <param name="reqId">回包用的 JSON-RPC id。</param>
    /// <param name="root">整个帧（params 在这里取）。</param>
    /// <param name="writeFrame">写回一帧（宿主侧已带 stdin 锁）。</param>
    public static async Task HandleAsync(
        string moduleId, string method, string reqId, JsonElement root, Action<object> writeFrame)
    {
        void Fail(int code, string message) =>
            writeFrame(new { jsonrpc = "2.0", id = reqId, error = new { code, message } });

        var handler = ModuleSurfaceBridge.Handler;
        if (handler == null)
        {
            Fail(-32603, "宿主未装配窗口系统（ui.* 不可用）");
            return;
        }

        string? surface = null;
        JsonElement? activation = null;
        if (root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            if (p.TryGetProperty("surface", out var s))
            {
                if (s.ValueKind == JsonValueKind.String) surface = s.GetString();
                else if (s.ValueKind != JsonValueKind.Null)
                {
                    Fail(ModuleSurfaceBridge.InvalidParams, "params.surface 必须是字符串");
                    return;
                }
            }
            if (p.TryGetProperty("activation", out var a) && a.ValueKind == JsonValueKind.Object)
                activation = a.Clone();   // 克隆：帧的 JsonDocument 生命周期不跨 await
        }

        ModuleSurfaceReply reply;
        try
        {
            reply = await handler(new ModuleSurfaceRequest(moduleId, method, surface, activation)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[moduleUi] {moduleId} {method} 处理异常：{ex.Message}");
            reply = ModuleSurfaceReply.Fail(ModuleSurfaceBridge.WindowCreateFailed, $"窗口系统异常：{ex.Message}");
        }

        if (reply.Ok)
            writeFrame(new { jsonrpc = "2.0", id = reqId, result = reply.Result });
        else
            Fail(reply.ErrorCode, reply.ErrorMessage);
    }
}
