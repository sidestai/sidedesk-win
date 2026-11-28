using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Services.Commands;

namespace SideDesk.Services.Plugins;

/// <summary>
/// HTML 插件命令桥（ADR-0031 P2，#389）：把 <c>window.sideDesk.registerCommand</c> 声明
/// 登记进统一命令总线；横向调用经 ExecuteScriptAsync 下行到 JS handler，
/// 回包经 <c>command.respond</c> 上行完成 pending。
///
/// <para><b>权限</b>：plugin.json permissions 须含 <see cref="RequiredPermission"/>
/// （"commands"，与 ai 权限同款默认拒绝）——无权限的 declare 被拒。</para>
///
/// <para><b>终态</b>：WebView 导航开始（JS 上下文将销毁）/ 宿主 Dispose →
/// <see cref="Dispose"/>：在飞调用全部以异常终态完成 + provider 摘除（总线侧 4104 语义）。
/// 插件页面重新加载后需重新 registerCommand（JS 侧命令表随上下文销毁）。</para>
///
/// <para><b>可测性</b>：WebView 往返以 <c>dispatchToScript</c> 委托注入（UI 线程调度由宿主负责），
/// 单测用假委托覆盖声明/回包/终态路径，不开真 WebView2。</para>
/// </summary>
public sealed class HtmlPluginCommandBridge : IDisposable
{
    /// <summary>命令注册所需权限 token（plugin.json permissions，大小写不敏感）。</summary>
    public const string RequiredPermission = "commands";

    private readonly CommandBus _bus;
    private readonly Func<string, Task> _dispatchToScript;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<object?>> _pending = new();
    private ICommandRegistry? _registry;
    private int _callSeq;
    private bool _disposed;

    /// <summary>本桥锁死的提供方 id（= 插件 id，命令全名前缀）。</summary>
    public string ProviderId { get; }

    /// <summary>plugin.json 是否声明了命令权限（默认拒绝）。</summary>
    public static bool HasPermission(PluginConfig config)
        => config.Permissions?.Any(p => RequiredPermission.Equals(p, StringComparison.OrdinalIgnoreCase)) == true;

    /// <param name="providerId">插件 id（命令全名前缀；非法/冒充 host 由 CommandBus 拒）。</param>
    /// <param name="bus">统一命令总线。</param>
    /// <param name="dispatchToScript">在 WebView 执行脚本的委托（宿主保证 UI 线程；脚本异常需传播）。</param>
    public HtmlPluginCommandBridge(string providerId, CommandBus bus, Func<string, Task> dispatchToScript)
    {
        _bus = bus;
        _dispatchToScript = dispatchToScript;
        _registry = bus.CreateRegistry(providerId, CommandProviderKind.Html, Services.Modules.ModuleTrustTier.Trusted);
        ProviderId = _registry.ProviderId;
    }

    /// <summary>
    /// 处理桥上行 <c>command.declare</c>：params.commands = [{name, description?, paramsSchema?}]。
    /// 无权限返回 false（宿主回 permissionDenied）；成功整集替换（幂等）。
    /// </summary>
    public bool HandleDeclare(PluginConfig config, JToken? parameters)
    {
        if (_disposed) return false;
        if (!HasPermission(config)) return false;
        if (_registry == null) return false;

        var declarations = new System.Collections.Generic.List<CommandDeclaration>();
        if ((parameters as JObject)?["commands"] is JArray cmds)
        {
            foreach (var c in cmds)
            {
                if (c is not JObject obj || obj["name"]?.Type != JTokenType.String) continue;
                var name = obj.Value<string>("name")!;
                declarations.Add(new CommandDeclaration(
                    name,
                    obj.Value<string>("description") ?? "",
                    (args, token) => InvokeThroughScriptAsync(name, args, token),
                    ParamsSchema: obj["paramsSchema"]?.Type == JTokenType.Object
                        ? System.Text.Json.JsonDocument.Parse(obj["paramsSchema"]!.ToString()).RootElement
                        : null));
            }
        }
        _registry.Declare(declarations);
        return true;
    }

    /// <summary>
    /// 处理桥上行 <c>command.invoke</c>（插件作为调用方横向调用）：params = {command, args?}。
    /// 结果经 completion 回调（宿主包装信封回 JS）。
    /// </summary>
    public void HandleInvoke(JToken? parameters, Action<bool, JToken?, JObject?> completion)
    {
        if (_disposed || _registry == null)
        {
            completion(false, null, new JObject { ["code"] = "bridgeGone", ["message"] = "command bridge unavailable" });
            return;
        }
        var obj = parameters as JObject;
        var command = obj?.Value<string>("command");
        if (string.IsNullOrEmpty(command))
        {
            completion(false, null, new JObject { ["code"] = "invalidParams", ["message"] = "command.invoke 需要 { command }" });
            return;
        }
        var argsToken = obj?["args"];
        System.Text.Json.JsonElement? args = null;
        if (argsToken is { Type: JTokenType.Object })
            args = System.Text.Json.JsonDocument.Parse(argsToken.ToString()).RootElement;

        _ = InvokeFromPluginAsync(command, args, completion);
    }

    private async Task InvokeFromPluginAsync(string command, System.Text.Json.JsonElement? args,
        Action<bool, JToken?, JObject?> completion)
    {
        try
        {
            var result = await _registry!.InvokeAsync(command, args).ConfigureAwait(false);
            if (result.Ok)
                completion(true, ToJToken(result.Result), null);
            else
                completion(false, null, new JObject { ["code"] = $"E{result.ErrorCode}", ["message"] = result.ErrorMessage });
        }
        catch (Exception ex) // 静默: 错误已结构化回传 JS 调用方（completion 回调），属正常协议面
        {
            completion(false, null, new JObject { ["code"] = "invokeFailed", ["message"] = ex.Message });
        }
    }

    /// <summary>总线结果 → JToken：统一经 System.Text.Json 文本转换（它认 JsonElement/POCO/record 全谱，
    /// Newtonsoft 的 FromObject 不认识 System.Text.Json 的 JsonElement）。</summary>
    private static JToken? ToJToken(object? value)
    {
        if (value == null) return null;
        if (value is JToken already) return already;
        return JToken.Parse(System.Text.Json.JsonSerializer.Serialize(value));
    }

    /// <summary>
    /// 处理桥上行 <c>command.respond</c>（JS handler 回包）：params = {callId, ok, result?|error?}。
    /// 未知/迟到 callId 静默丢弃（记日志）。
    /// </summary>
    public void HandleRespond(JToken? parameters)
    {
        var obj = parameters as JObject;
        var callId = obj?.Value<string>("callId");
        if (string.IsNullOrEmpty(callId) || !_pending.TryRemove(callId!, out var tcs)) return;

        var ok = obj!.Value<bool?>("ok") == true;
        if (ok)
        {
            var resultToken = obj["result"];
            tcs.TrySetResult(resultToken == null || resultToken.Type == JTokenType.Null
                ? null
                : System.Text.Json.JsonDocument.Parse(resultToken.ToString()).RootElement);
        }
        else
        {
            var message = obj["error"]?.Type == JTokenType.String
                ? obj.Value<string>("error")
                : obj["error"]?["message"]?.Type == JTokenType.String ? obj["error"]!.Value<string>("message") : "command handler failed";
            tcs.TrySetException(new InvalidOperationException(message));
        }
    }

    /// <summary>
    /// 总线调用 → 下行脚本 <c>__sdCommandCall(callId, name, args)</c> → 等 respond（或取消/销毁）。
    /// 脚本派发失败 / handler 失败 → 异常（总线 handler_error）；取消 → OperationCanceledException（4101/4104）。
    /// </summary>
    private async Task<object?> InvokeThroughScriptAsync(string name, System.Text.Json.JsonElement? args,
        CancellationToken token)
    {
        var callId = "c" + Interlocked.Increment(ref _callSeq);
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[callId] = tcs;
        try
        {
            // args 以 JSON 字面量内插（JSON 是合法 JS 对象字面量）；callId/name 为宿主生成/kebab 校验值，无注入面
            var argsLiteral = args.HasValue ? args.Value.GetRawText() : "null";
            await _dispatchToScript(
                $"window.sideDesk.__sdCommandCall('{callId}',{System.Text.Json.JsonSerializer.Serialize(name)},{argsLiteral})")
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _pending.TryRemove(callId, out _);
            throw new InvalidOperationException($"webview dispatch failed: {ex.Message}", ex);
        }

        var cancelled = Task.Delay(Timeout.Infinite, token);
        var done = await Task.WhenAny(tcs.Task, cancelled).ConfigureAwait(false);
        if (done != tcs.Task)
        {
            _pending.TryRemove(callId, out _);
            throw new OperationCanceledException(token);
        }
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// JS 上下文销毁（导航开始）：在飞调用全部终态 + provider 摘除。
    /// **桥可继续使用**——页面重新加载后 JS 重新 registerCommand 即恢复（registry 无状态，可重复 Declare）。
    /// </summary>
    public void Reset()
    {
        foreach (var (_, tcs) in _pending)
            tcs.TrySetException(new InvalidOperationException("webview gone（插件上下文销毁/导航离开）"));
        _pending.Clear();
        _bus.RemoveProvider(ProviderId);
    }

    /// <summary>宿主释放（HtmlPluginHost.Dispose）：Reset + 桥永久停用。幂等。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _registry = null;
        Reset();
    }
}
