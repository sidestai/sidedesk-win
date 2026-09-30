using System;
using System.Collections.Generic;
using System.Text.Json;

namespace SideDesk.Services.Modules;

/// <summary>
/// 宿主能力 API Bus（ADR-0018 §4 / ADR-0019 §2 调用时刻，#162 v1）：
/// 模块 → 宿主的 method 调用路由。每次调用前查**能力授权**（声明的能力族是否覆盖该方法，
/// 与握手同判据）+ 落审计日志（v1 口径 = RuntimeLog；DB 审计另批）。
///
/// <para>宿主启动时 <see cref="Register"/> 基础能力实现；模块**不得**注册（能力提供方唯一
/// 属清单/握手时刻，ADR-0019 §3）。未授权/未注册的调用都被拒且可观测（JSON-RPC error）。</para>
///
/// <para>线程安全：handler 表启动期注册后只读；handler 自身需自行保证线程安全
/// （v1 的实现均为无状态或并发容器）。</para>
/// </summary>
public sealed class ModuleApiBus
{
    /// <summary>能力调用结果：Ok=false 时 ErrorCode/ErrorMessage 走 JSON-RPC error 帧回模块。</summary>
    public sealed record BusResult(bool Ok, object? Result = null, int ErrorCode = 0, string ErrorMessage = "")
    {
        public static BusResult Success(object? result = null) => new(true, result);
        public static BusResult Fail(int code, string message) => new(false, null, code, message);
    }

    /// <summary>null 参数 → 空 object（可选参数的 handler 内自行容错）。</summary>
    private static JsonElement ArgsOrEmpty(JsonElement? args)
        => args ?? JsonDocument.Parse("{}").RootElement;

    public delegate BusResult Handler(string moduleId, JsonElement? args);

    /// <summary>进程级默认 Bus（宿主能力全集）。测试可另建实例隔离。</summary>
    public static ModuleApiBus Default { get; } = CreateDefault();

    private readonly Dictionary<string, Handler> _handlers = new(StringComparer.Ordinal);

    /// <summary>已注册的宿主能力方法（审计/诊断用）。</summary>
    public IReadOnlyCollection<string> RegisteredMethods => _handlers.Keys;

    /// <summary>注册宿主能力实现（宿主启动时调用；重名注册抛——能力方法全局唯一）。</summary>
    public void Register(string method, Handler handler)
    {
        if (_handlers.ContainsKey(method))
            throw new InvalidOperationException($"API Bus 方法重复注册：{method}");
        _handlers[method] = handler;
    }

    /// <summary>
    /// 路由一次模块调用（ADR-0019 §2 调用时刻）：授权检查 → 派发 → 审计。
    /// 错误码：2001 = capability_not_declared（调用了未声明的能力族）；-32601 = 未知方法。
    /// </summary>
    public BusResult Invoke(string moduleId, IReadOnlyList<string> declaredCapabilities, string method, JsonElement? args)
    {
        // 调用时刻授权（ADR-0019 §2 第三时刻，#163）：模块被拒/未种子 → 恒拒（fail-closed）
        var grant = ModuleAuthorizationStore.Get(moduleId);
        if (grant is not { Status: ModuleAuthorizationStore.ModuleGrant.Granted })
        {
            SideDesk.Framework.RuntimeLog.Info("Modules",
                $"[api-bus] 审计 拒绝 {moduleId} {method}（capability_not_granted：模块授权 = {grant?.Status ?? "无记录"}）");
            return BusResult.Fail(2002, $"capability_not_granted: {method}（模块未被授权）");
        }

        // 声明覆盖检查：method 必须被该模块**握手声明**的能力族覆盖（CapabilityRegistry 同判据）
        if (!CapabilityRegistry.DeclaredCovers(declaredCapabilities, method))
        {
            SideDesk.Framework.RuntimeLog.Info("Modules",
                $"[api-bus] 审计 拒绝 {moduleId} {method}（capability_not_declared）");
            return BusResult.Fail(2001, $"capability_not_declared: {method}");
        }

        if (!_handlers.TryGetValue(method, out var handler))
        {
            SideDesk.Framework.RuntimeLog.Info("Modules",
                $"[api-bus] 审计 拒绝 {moduleId} {method}（已声明但宿主未实现）");
            return BusResult.Fail(-32601, $"method not implemented: {method}");
        }

        var result = handler(moduleId, args);
        // 审计（v1 = RuntimeLog 口径；DB 审计另批）
        SideDesk.Framework.RuntimeLog.Info("Modules",
            $"[api-bus] 审计 {moduleId} {method} → {(result.Ok ? "ok" : $"err {result.ErrorCode}")}");
        return result;
    }

    /// <summary>构建 v1 宿主基础能力集（log/test/store；http 族 v1 显式未实现）。</summary>
    public static ModuleApiBus CreateDefault()
    {
        var bus = new ModuleApiBus();

        bus.Register("log.write", (moduleId, a0) =>
        {
            var args = ArgsOrEmpty(a0);
            var level = args.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.String
                ? lv.GetString() ?? "info" : "info";
            var message = args.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            var category = "Modules";
            switch (level.ToLowerInvariant())
            {
                case "warn": SideDesk.Framework.RuntimeLog.Warn(category, message); break;
                case "error": SideDesk.Framework.RuntimeLog.Error(category, message); break;
                default: SideDesk.Framework.RuntimeLog.Info(category, $"[{moduleId}] {message}"); break;
            }
            return BusResult.Success(new { written = true });
        });

        bus.Register("test.echo", (moduleId, a0) => BusResult.Success(new { echo = ArgsOrEmpty(a0).Clone() }));

        // store.*：v1 = 进程内每模块命名空间（宿主重启即失——持久化另批）
        var store = new Dictionary<string, string>(StringComparer.Ordinal);
        bus.Register("store.set", (moduleId, a0) =>
        {
            var args = ArgsOrEmpty(a0);
            var key = $"{moduleId}/{args.GetProperty("key").GetString()}";
            store[key] = args.GetProperty("value").GetString() ?? "";
            return BusResult.Success(new { saved = true });
        });
        bus.Register("store.get", (moduleId, a0) =>
        {
            var args = ArgsOrEmpty(a0);
            var key = $"{moduleId}/{args.GetProperty("key").GetString()}";
            return store.TryGetValue(key, out var v)
                ? BusResult.Success(new { value = v })
                : BusResult.Success(new { value = (string?)null });
        });

        // http.*：安全面大（出站代理/白名单），v1 显式未实现——调用方拿到明确错误而非悬等
        bus.Register("http.fetch", (_, _) =>
            BusResult.Fail(-32000, "http.* v1 未实现（安全设计另批，ADR-0019 §6）"));

        return bus;
    }
}
