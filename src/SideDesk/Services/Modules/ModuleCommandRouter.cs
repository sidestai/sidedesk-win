using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Commands;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块命令路由器（ADR-0031 P2，#389）：把 <see cref="IModuleRuntime.CommandsDeclared"/>
/// 声明登记进统一命令总线，横向调用经 <c>command.invoke</c> 下发到模块运行时。
///
/// <para><b>接线模型</b>：<see cref="ModuleRuntimePool"/> 在 Acquire/Release 一处调用
/// <see cref="Wire"/>/<see cref="Unwire"/>（与 ApiBus 挂载同模式）——消费方（各模块服务）
/// 不感知本类的存在。WASM 不可信层恒不接线（ABI v1 无上行通道 + 一期恒拒）。</para>
///
/// <para><b>错误透传</b>：模块回 <see cref="ModuleReply"/> 业务错误 →
/// <see cref="CommandBus.CommandResult.Fail"/>（总线 flatten 语义把错误码原样带给调用方）；
/// 边界失败（进程退出等，InvokeAsync 抛）→ 总线 handler_error（-32603），
/// 若 provider 已被摘除则 provider_gone（4104）。</para>
///
/// <para><b>终态</b>：运行时 <see cref="IModuleRuntime.Faulted"/>（含 Exited）或池 Release
/// → <see cref="Unwire"/> → <see cref="CommandBus.RemoveProvider"/>（在飞调用 4104 终态）。</para>
/// </summary>
public sealed class ModuleCommandRouter
{
    private readonly CommandBus _bus;

    /// <summary>已接线运行时（引用相等键：同一模块多次 Acquire 是不同实例，各自接线/摘除）。</summary>
    private readonly ConcurrentDictionary<IModuleRuntime, byte> _wired =
        new(ReferenceEqualityComparer.Instance);

    public ModuleCommandRouter(CommandBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        _bus = bus;
    }

    /// <summary>接线一个运行时（池 Acquire 后调用；幂等）。不可信层直接不接（一期恒拒）。</summary>
    public void Wire(IModuleRuntime runtime)
    {
        if (runtime.Tier == ModuleTrustTier.Untrusted) return;
        if (!_wired.TryAdd(runtime, 0)) return;
        runtime.CommandsDeclared += decls => OnDeclared(runtime, decls);
        runtime.Faulted += _ => Unwire(runtime);
    }

    /// <summary>摘除一个运行时的全部命令（池 Release / 故障时调用；幂等）。</summary>
    public void Unwire(IModuleRuntime runtime)
    {
        if (!_wired.TryRemove(runtime, out _)) return;
        _bus.RemoveProvider(runtime.ModuleId);
    }

    /// <summary>命令声明 → 总线注册（帧泵后台线程触发；Declare 并发安全且坏声明只记审计）。</summary>
    private void OnDeclared(IModuleRuntime runtime, IReadOnlyList<ModuleCommandDecl> decls)
    {
        var registry = _bus.CreateRegistry(runtime.ModuleId, CommandProviderKind.Sidecar, runtime.Tier);
        registry.Declare(decls.Select(d => new CommandDeclaration(
            d.Name,
            string.IsNullOrEmpty(d.Description) ? $"module {runtime.ModuleId} command {d.Name}" : d.Description,
            (args, token) => InvokeModuleAsync(runtime, d.Name, args, token),
            d.ParamsSchema)));
    }

    /// <summary>
    /// 横向调用下发：method=command.invoke，params={name, args}。
    /// 总线预算（CancellationToken）主导取消 —— InvokeAsync 的 timeoutMs 取宽值（120s），
    /// token 取消时立刻以 4101/4104 终态返回，底层 invoke 超时后自行终结。
    /// </summary>
    private static async Task<object?> InvokeModuleAsync(IModuleRuntime runtime, string name,
        JsonElement? args, CancellationToken token)
    {
        var invoke = runtime.InvokeAsync("command.invoke", new { name, args }, timeoutMs: 120_000);
        var cancelled = Task.Delay(Timeout.Infinite, token);
        var done = await Task.WhenAny(invoke, cancelled).ConfigureAwait(false);
        if (done != invoke)
        {
            // 总线预算先到期：invoke 成为孤儿（底层超时后自行终结），观察其异常防 Unobserved
            _ = invoke.ContinueWith(
                t => SideDesk.Framework.RuntimeLog.Debug("Commands",
                    $"[router] 下行调用孤儿任务 {name}：{t.Exception?.GetBaseException().Message}"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw new OperationCanceledException(token);
        }
        var reply = await invoke.ConfigureAwait(false);
        // 业务错误 → CommandResult（总线 flatten 透传错误码）；错误码 0 兜底 -32603
        return reply.IsError
            ? CommandBus.CommandResult.Fail(reply.ErrorCode != 0 ? reply.ErrorCode : -32603,
                string.IsNullOrEmpty(reply.ErrorMessage) ? $"module error: {name}" : reply.ErrorMessage)
            : reply.Result;
    }
}
