using System;
using System.Text.Json;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块窗口激活请求（`ui.open` / `ui.close` 帧归一后的形状，#774）。
/// </summary>
/// <param name="ModuleId">发起请求的模块 id（来自握手，不信任帧内容）。</param>
/// <param name="Method">`ui.open` 或 `ui.close`。</param>
/// <param name="Surface">模块请求的挂载面（`"tool"` / `"overlay"`）；null = 让宿主按 mounts 取缺省。</param>
/// <param name="Activation">深度链接载荷：模块自定义 JSON，宿主**不解析、不校验、原样透传**。null = 无附加上下文。</param>
public sealed record ModuleSurfaceRequest(string ModuleId, string Method, string? Surface, JsonElement? Activation);

/// <summary>
/// 模块窗口激活结果（写回 `ui.open`/`ui.close` 的终态）。恰好一个终态：成功给 Result，失败给码与文案。
/// </summary>
/// <param name="Ok">true = 成功（`result` 帧）；false = 失败（`error` 帧）。</param>
/// <param name="ErrorCode">失败时的 JSON-RPC 错误码：4201 / 4202 / 4203 / -32602。</param>
/// <param name="ErrorMessage">失败时的中文说明（面向模块作者的诊断，不进 UI 词典——协议层文本按 docs/i18n.md 豁免）。</param>
/// <param name="Result">成功时的 result 载荷（`{focused, surface}` 或 `{closed, surface}`）。</param>
public sealed record ModuleSurfaceReply(bool Ok, int ErrorCode, string ErrorMessage, object? Result)
{
    /// <summary>成功终态。</summary>
    public static ModuleSurfaceReply Success(object result) => new(true, 0, "", result);

    /// <summary>失败终态（error 帧）。</summary>
    public static ModuleSurfaceReply Fail(int code, string message) => new(false, code, message, null);
}

/// <summary>
/// 模块窗口系统的**接缝**：服务层（<see cref="ModuleSidecarHost"/>）把 `ui.open`/`ui.close` 交到这里，
/// 实现在 UI 层（`Windows/ModuleSurfaceHost`），由组合根装配时注入——服务层不得反向引用 WPF 窗口类型
/// （领域依赖方向门禁；与 `PluginInstallPipeline.UiDispatcher` 同一套做法）。
///
/// <para>为什么接缝放服务层而不是让 UI 订阅事件：帧的终态**必须由处理方决定**（成功/错误码/result 形状），
/// 事件是单向广播，广播方拿不到返回值就只能猜着回包——那就是第二份判据。</para>
///
/// <para>未装配（旧测试宿主 / 无 UI 的宿主）时 <see cref="Handler"/> 为 null，宿主回 -32603 让模块侧
/// 立刻显形，不做"假装成功"的兜底。</para>
/// </summary>
public static class ModuleSurfaceBridge
{
    /// <summary>模块 mounts 不含任何 UI 形态（协议 §三错误码表）。</summary>
    public const int NoUiSurface = 4201;

    /// <summary>请求的 surface 未在 mounts 中声明。</summary>
    public const int SurfaceNotDeclared = 4202;

    /// <summary>窗口创建失败（瞬态，可重试）。</summary>
    public const int WindowCreateFailed = 4203;

    /// <summary>params 形态非法（-32602，JSON-RPC 标准码）。</summary>
    public const int InvalidParams = -32602;

    /// <summary>
    /// UI 侧处理器（组合根装配期赋值，见 `AppBootstrap.WireUiCallbacks`）。null = 宿主未装配窗口系统。
    /// </summary>
    public static Func<ModuleSurfaceRequest, Task<ModuleSurfaceReply>>? Handler { get; set; }
}
