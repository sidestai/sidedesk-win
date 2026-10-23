using System.Text.Json;

namespace SideDesk.Services.Modules;

/// <summary>
/// 一次模块调用的回复：业务失败（<see cref="IsError"/>，码段语义见 ADR-0018 §6）与
/// 成功 result 严格分流 —— 调用方永远拿到明确形态，没有"看起来像成功"的第三种。
///
/// <para>**独立成文件**（#769 后续）：原本内联在 `ModuleSidecarHost.cs` 顶部，但它被 7 个文件
/// 使用（宿主/运行时/命令路由/测试），是独立契约而非宿主的附属品；且宿主是冻结巨类
/// （ADR-0011），契约搬走后新职责才放得进去。</para>
/// </summary>
public sealed class ModuleReply
{
    public bool IsError { get; init; }
    public JsonElement? Result { get; init; }
    public int ErrorCode { get; init; }
    public string ErrorMessage { get; init; } = "";
    public JsonElement? ErrorData { get; init; }

    /// <summary>从响应帧（有 `id`）构造：`error` 在场 = 业务失败（code/message/data 保真上抛，
    /// 调用方按码段映射 UI）；否则取 `result`（克隆——帧的 JsonDocument 生命周期不跨 await）。</summary>
    public static ModuleReply FromFrame(JsonElement root)
    {
        if (root.TryGetProperty("error", out var err))
        {
            return new ModuleReply
            {
                IsError = true,
                ErrorCode = err.TryGetProperty("code", out var c) ? c.GetInt32() : 0,
                ErrorMessage = err.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "",
                ErrorData = err.TryGetProperty("data", out var d) ? d.Clone() : null,
            };
        }
        return new ModuleReply
        {
            IsError = false,
            Result = root.TryGetProperty("result", out var r) ? r.Clone() : (JsonElement?)null,
        };
    }
}
