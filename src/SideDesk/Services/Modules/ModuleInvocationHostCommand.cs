using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Commands;

namespace SideDesk.Services.Modules;

/// <summary>
/// 把模块外部调用桥挂上统一命令总线的**宿主入口**（#742）：注册一条
/// <c>host.module-invoke</c>，参数 <c>{ invocation, value? }</c>。
///
/// <para><b>为什么经命令总线而不是新开一条 IPC</b>：总线本来就承担「任意提供方注册、任意调用方
/// 横向调用」（ADR-0031），且已经有两个现成外部面——<c>sd.exe invoke</c>（CLI）与
/// <c>127.0.0.1:19193</c> 的 HTTP 端点。挂在它上面，「脚本/外部程序调 <c>module::vcode::open</c>」
/// 今天就能用，不必等自定义 scheme 与单实例转发那一层基建。</para>
///
/// <para><b>返回形状</b>：<c>{ state, moduleId, method, errorCode, errorMessage }</c>，四态
/// （ok / not_installed / artifact_missing / spawn_failed / module_error）原样透出——
/// 调用方据此决定引导，宿主不把它压成布尔。</para>
/// </summary>
public static class ModuleInvocationHostCommand
{
    /// <summary>命令短名（全名 = <c>host.module-invoke</c>）。</summary>
    public const string CommandName = "module-invoke";

    /// <summary>参数 schema（目录展示用；与 handler 的取值判据同源）。</summary>
    private static readonly JsonElement ParamsSchema = JsonDocument.Parse("""
    {
      "type": "object",
      "properties": {
        "invocation": { "type": "string", "description": "module::<moduleId>::<method>" },
        "value": { "type": "string", "description": "带值动作的值（可选）" }
      },
      "required": ["invocation"]
    }
    """).RootElement.Clone();

    /// <summary>
    /// 在总线上注册（宿主装配期调一次；重复注册由总线的整集替换语义吸收）。
    /// provider 固定 <c>host</c>——这是宿主自己的入口，不是模块的命令。
    /// </summary>
    public static void Register(CommandBus bus, ModuleInvocationRouter router)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(router);

        var registry = bus.CreateRegistry(CommandBus.HostProviderId, CommandProviderKind.Host, ModuleTrustTier.Trusted);
        registry.Declare(new[]
        {
            new CommandDeclaration(
                CommandName,
                "调用一个已装模块的方法（外部词法 module::<id>::<method>）",
                (args, token) => InvokeAsync(router, args, token),
                ParamsSchema),
        });
        Framework.RuntimeLog.Info("Modules",
            $"[module-invoke] 已挂宿主命令 {CommandBus.HostProviderId}.{CommandName}（外部词法 {ModuleInvocationRouter.Scheme}<id>::<method>）");
    }

    private static async Task<object?> InvokeAsync(ModuleInvocationRouter router, JsonElement? args, CancellationToken token)
    {
        if (args is not { } a || a.ValueKind != JsonValueKind.Object
            || !a.TryGetProperty("invocation", out var inv) || inv.ValueKind != JsonValueKind.String)
        {
            // 参数不合规是**调用方的错**，回一个明确终态而不是抛（总线 handler 抛异常会被翻成 -32603，
            // 那会把「参数写错」说成「宿主内部错误」）
            return new
            {
                state = "invalid_args",
                moduleId = "",
                method = "",
                errorCode = -32602,
                errorMessage = "需要 { invocation: \"module::<id>::<method>\", value?: string }",
            };
        }

        var value = a.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        // 超时预算由总线给（默认 10s）；模块调用可能比它长——这里把 token 透给外层等待即可
        var result = await router.InvokeAsync(inv.GetString()!, value, guideOnNotInstalled: true).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        return new
        {
            state = result.State.ToString().ToLowerInvariant(),
            moduleId = result.ModuleId,
            method = result.Method,
            errorCode = result.ErrorCode,
            errorMessage = result.ErrorMessage,
            message = result.Message,
            result = result.Result,
        };
    }
}
