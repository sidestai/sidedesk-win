using System;
using System.Threading.Tasks;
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

    /// <summary>取字符串参数（存在且为 string 才 true；store.* 等参数校验共用）。</summary>
    private static bool TryGetString(JsonElement args, string name, out string value)
    {
        value = "";
        if (!args.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return false;
        value = el.GetString() ?? "";
        return true;
    }

    /// <summary>
    /// 从 <c>args.url</c> 取主机名（缺失 / 非绝对 URL → null）。出网闸（ADR-0028）的判据输入。
    /// null 与空串都落到"拒"——**不回退成放行**（ADR-0018 §6 硬规则 3 的同一个态度）。
    /// </summary>
    private static string? TryReadHost(JsonElement? args)
    {
        if (args is not { } a || a.ValueKind != JsonValueKind.Object) return null;
        if (!a.TryGetProperty("url", out var u) || u.ValueKind != JsonValueKind.String) return null;
        return Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri) ? uri.Host : null;
    }

    /// <summary>v2：异步 handler（http.fetch 等异步 I/O 能力）。与帧泵串行 await（ADR-0023 §4）。</summary>
    public delegate Task<BusResult> Handler(string moduleId, JsonElement? args);

    /// <summary>同步能力实现的注册捷径（log/store/test 等无 I/O 或纯内存操作）。</summary>
    public void RegisterSync(string method, Func<string, JsonElement?, BusResult> handler)
        => Register(method, (moduleId, args) => Task.FromResult(handler(moduleId, args)));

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
    /// 路由一次模块调用（ADR-0019 §2 调用时刻）：授权检查 → 声明覆盖 → **按层的出网闸** → 派发 → 审计。
    /// 错误码：2001 = capability_not_declared（调用了未声明的能力族）；2003 = http.denied（请求本身不合规）；
    /// 2009 = http.domain_not_authorized（不可信模块的出站主机未获安装期授权，ADR-0028）；-32601 = 未知方法。
    /// </summary>
    /// <param name="tier">调用方的信任层。默认 <see cref="ModuleTrustTier.Trusted"/>（既有调用点语义不变）；
    /// **沙箱宿主必须显式传 <see cref="ModuleTrustTier.Untrusted"/>**，否则出网闸不生效。</param>
    public async Task<BusResult> InvokeAsync(string moduleId, IReadOnlyList<string> declaredCapabilities,
        string method, JsonElement? args, ModuleTrustTier tier = ModuleTrustTier.Trusted)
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

        // 按层的出网闸（ADR-0028 / #292）：不可信模块的 http.* 只放行**安装期逐主机授权**的目标。
        // 可信层不设这道闸 —— 出网白名单对付的是"模块主动作恶"（ADR-0026 §1），不是"可信模块被诱导"。
        // 注意 SSRF 黑名单（ADR-0023）**两层都仍然生效**：白名单是允许清单、黑名单是禁止清单，
        // 两层都过才出站（纵深，不是替代）。
        if (tier == ModuleTrustTier.Untrusted && method.StartsWith("http.", StringComparison.Ordinal))
        {
            var host = TryReadHost(args);
            if (host is null)
            {
                SideDesk.Framework.RuntimeLog.Info("Modules",
                    $"[api-bus] 审计 拒绝 {moduleId} {method}（http.denied：请求缺少或非法的 url）");
                return BusResult.Fail(2003, "http.denied: 缺少或非法的 url");
            }
            if (!ModuleAuthorizationStore.IsHttpDomainGranted(moduleId, host))
            {
                SideDesk.Framework.RuntimeLog.Info("Modules",
                    $"[api-bus] 审计 拒绝 {moduleId} {method}（http.domain_not_authorized：{host}）");
                return BusResult.Fail(2009,
                    $"http.domain_not_authorized: {host}（不可信模块的出站需安装期授权，ADR-0028）");
            }
        }

        if (!_handlers.TryGetValue(method, out var handler))
        {
            SideDesk.Framework.RuntimeLog.Info("Modules",
                $"[api-bus] 审计 拒绝 {moduleId} {method}（已声明但宿主未实现）");
            return BusResult.Fail(-32601, $"method not implemented: {method}");
        }

        var result = await handler(moduleId, args).ConfigureAwait(false);
        // 审计（v1 = RuntimeLog 口径；DB 审计另批）
        SideDesk.Framework.RuntimeLog.Info("Modules",
            $"[api-bus] 审计 {moduleId} {method} → {(result.Ok ? "ok" : $"err {result.ErrorCode}")}");
        return result;
    }

    /// <summary>构建 v1 宿主基础能力集（log/test/store；http 族 v1 显式未实现）。</summary>
    public static ModuleApiBus CreateDefault()
    {
        var bus = new ModuleApiBus();

        bus.RegisterSync("log.write", (moduleId, a0) =>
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

        bus.RegisterSync("test.echo", (moduleId, a0) => BusResult.Success(new { echo = ArgsOrEmpty(a0).Clone() }));

        // store.*（ADR-0032 S1，#406）：per-plugin SQLite 持久化（PluginDatabaseService，
        // plugin-data/<moduleId>.db）——库即命名空间，key 不再拼前缀；宿主重启数据仍在；
        // 卸载即删文件。参数缺失/非法回 3001（不抛——handler 异常会炸帧泵）。
        bus.RegisterSync("store.set", (moduleId, a0) =>
        {
            var args = ArgsOrEmpty(a0);
            if (!TryGetString(args, "key", out var key) || !TryGetString(args, "value", out var value))
                return BusResult.Fail(3001, "store.set 需要 { key, value }（字符串）");
            Services.Plugins.PluginDatabaseService.Set(moduleId, key, value);
            return BusResult.Success(new { saved = true });
        });
        bus.RegisterSync("store.get", (moduleId, a0) =>
        {
            var args = ArgsOrEmpty(a0);
            if (!TryGetString(args, "key", out var key))
                return BusResult.Fail(3001, "store.get 需要 { key }");
            return BusResult.Success(new { value = Services.Plugins.PluginDatabaseService.Get(moduleId, key) });
        });
        bus.RegisterSync("store.delete", (moduleId, a0) =>
        {
            var args = ArgsOrEmpty(a0);
            if (!TryGetString(args, "key", out var key))
                return BusResult.Fail(3001, "store.delete 需要 { key }");
            return BusResult.Success(new { deleted = Services.Plugins.PluginDatabaseService.Delete(moduleId, key) });
        });
        bus.RegisterSync("store.keys", (moduleId, a0)
            => BusResult.Success(new { keys = Services.Plugins.PluginDatabaseService.Keys(moduleId) }));

        // http.*（ADR-0023）：受限出站——SSRF 黑名单 + 硬上限 + 审计；授权闸在 InvokeAsync 前置
        bus.Register("http.fetch", HttpFetchAsync);

        return bus;
    }

    // ==================== http.fetch（ADR-0023：受限出站） ====================

    /// <summary>总超时（连接+读，ADR-0023 §2）。</summary>
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);
    private const int ResponseCapBytes = 2 * 1024 * 1024;   // 2 MiB
    private const int RequestCapBytes = 64 * 1024;          // 64 KiB

    // 请求头白名单（ADR-0023 §3，#850）：鉴权与内容协商三类，够接 OpenAI 兼容接口。
    // 按白名单收口而非黑名单——注入面靠"允许什么"定义，不靠"禁止什么"。
    private static readonly string[] HeaderAllowList = { "authorization", "content-type", "accept" };
    private const int HeaderCapCount = 8;
    private const int HeaderValueCapBytes = 4 * 1024;       // 单值 4 KiB
    private const int HeaderNameCapChars = 64;

    /// <summary>共享客户端（禁自动重定向——3xx 原样返回，跳转由模块再发一次、经同一黑名单，ADR-0023 §3）。</summary>
    private static readonly System.Net.Http.HttpClient SharedHttp = CreateHttpClient(null);

    /// <summary>测试缝隙（ADR-0003 属性形态）：注入假 HttpMessageHandler（不打真网）。</summary>
    internal static Func<System.Net.Http.HttpMessageHandler>? HttpHandlerOverride;

    /// <summary>测试缝隙：注入假 DNS 解析（SSRF 卫兵不打真网）。</summary>
    internal static Func<string, System.Net.IPAddress[]>? DnsResolverOverride;

    private static System.Net.Http.HttpClient CreateHttpClient(System.Net.Http.HttpMessageHandler? handler)
        => new(handler ?? new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = HttpTimeout };

    private static async Task<BusResult> HttpFetchAsync(string moduleId, JsonElement? a0)
    {
        var args = ArgsOrEmpty(a0);
        if (!args.TryGetProperty("url", out var uEl) || uEl.ValueKind != JsonValueKind.String)
            return BusResult.Fail(2003, "http.denied: 缺少 url");
        if (!Uri.TryCreate(uEl.GetString(), UriKind.Absolute, out var uri))
            return BusResult.Fail(2003, "http.denied: 非法或非绝对 URL");

        // SSRF 黑名单（ADR-0023 §1）：解析全部 IP，任一命中即拒
        var blocked = GuardBlockedHost(uri);
        if (blocked != null)
        {
            SideDesk.Framework.RuntimeLog.Info("Modules", $"[api-bus] http {moduleId} GET {uri.Host} → 拒（{blocked}）");
            return BusResult.Fail(2003, $"http.denied: {blocked}（{uri.Host}）");
        }

        var method = "GET";
        if (args.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String
            && mEl.GetString() is { Length: > 0 } ms)
        {
            method = ms.ToUpperInvariant();
            if (method is not ("GET" or "POST"))
                return BusResult.Fail(2007, $"http.method: 仅支持 GET/POST（收到 {method}）");
        }
        string? body = args.TryGetProperty("body", out var bEl) && bEl.ValueKind == JsonValueKind.String
            ? bEl.GetString() : null;
        if (body != null && System.Text.Encoding.UTF8.GetByteCount(body) > RequestCapBytes)
            return BusResult.Fail(2006, $"http.request_too_large: 请求体超 {RequestCapBytes} 字节");

        var headerError = ReadHeaders(args, out var headers);
        if (headerError != null)
        {
            // 只记头名/原因，永不记值（Authorization 的值不能进日志）
            SideDesk.Framework.RuntimeLog.Info("Modules", $"[api-bus] http {moduleId} {method} {uri.Host} → 拒（{headerError}）");
            return BusResult.Fail(2003, $"http.denied: {headerError}");
        }

        try
        {
            var client = HttpHandlerOverride != null ? CreateHttpClient(HttpHandlerOverride()) : SharedHttp;
            using var req = BuildRequest(method, uri, body, headers);

            using var resp = await client.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            var contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            byte[] bytes;
            using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                bytes = await ReadCappedAsync(stream, ResponseCapBytes).ConfigureAwait(false);

            SideDesk.Framework.RuntimeLog.Info("Modules",
                $"[api-bus] http {moduleId} {method} {uri} → {(int)resp.StatusCode} {bytes.Length}B{HeaderNamesForAudit(headers)}");
            // 线上形状按契约小写（ADR-0023 §6 / ADR-0020 教训）
            return BusResult.Success(new { status = (int)resp.StatusCode, contentType, body = System.Text.Encoding.UTF8.GetString(bytes) });
        }
        catch (OperationCanceledException)
        {
            return BusResult.Fail(2004, $"http.timeout: {HttpTimeout.TotalSeconds:0}s 内未完成");
        }
        catch (HttpTooLargeException)
        {
            return BusResult.Fail(2005, $"http.too_large: 响应超 {ResponseCapBytes} 字节");
        }
        catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Info("Modules", $"[api-bus] http {moduleId} {method} {uri} → 传输错误 {ex.Message}");
            return BusResult.Fail(2008, $"http.error: {ex.Message}");
        }
    }

    /// <summary>组装请求：body 走既有内容类型，白名单头按"内容头 / 请求头"分别挂上（#850）。</summary>
    private static System.Net.Http.HttpRequestMessage BuildRequest(string method, Uri uri, string? body,
        List<(string Name, string Value)> headers)
    {
        var req = new System.Net.Http.HttpRequestMessage(new System.Net.Http.HttpMethod(method), uri);
        if (body != null)
            req.Content = new System.Net.Http.StringContent(body, System.Text.Encoding.UTF8, "text/plain");
        foreach (var (name, value) in headers)
        {
            if (name == "content-type")
            {
                // 内容头只能在有 body 时覆盖（无 body 强塞会造出空体请求）
                if (req.Content != null)
                    req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(value);
                continue;
            }
            // 请求头走 TryAddWithoutValidation：值的合法字符集已在上游按 CR/LF 与长度校验过
            req.Headers.TryAddWithoutValidation(name, value);
        }
        return req;
    }

    /// <summary>
    /// 解析可选的 <c>headers</c> 参数（ADR-0023 §3，#850）：string→string 对象，逐头白名单 +
    /// 数量/长度上限 + 拒 CR/LF（头注入面）。返回 null 表示通过，否则是拒绝原因（调用方转 2003）。
    /// </summary>
    private static string? ReadHeaders(JsonElement args, out List<(string Name, string Value)> headers)
    {
        headers = new List<(string, string)>();
        if (!args.TryGetProperty("headers", out var hEl) || hEl.ValueKind == JsonValueKind.Null)
            return null;
        if (hEl.ValueKind != JsonValueKind.Object)
            return "headers 必须是对象";

        var count = 0;
        foreach (var p in hEl.EnumerateObject())
        {
            if (++count > HeaderCapCount)
                return $"headers 超过 {HeaderCapCount} 个";

            var name = p.Name;
            if (name.Length == 0 || name.Length > HeaderNameCapChars)
                return $"header 名长度非法（1..{HeaderNameCapChars}）: {name}";
            if (p.Value.ValueKind != JsonValueKind.String)
                return $"header 值必须是字符串: {name}";

            var value = p.Value.GetString() ?? "";
            if (System.Text.Encoding.UTF8.GetByteCount(value) > HeaderValueCapBytes)
                return $"header 值超 {HeaderValueCapBytes} 字节: {name}";
            if (value.Contains('\r') || value.Contains('\n'))
                return $"header 值含 CR/LF: {name}";

            var lower = name.ToLowerInvariant();
            if (System.Array.IndexOf(HeaderAllowList, lower) < 0)
                return $"header_not_allowed: {name}";
            if (lower == "content-type" && !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(value, out _))
                return "content-type 值非法（无法解析为媒体类型）";   // 不回显值：拒绝原因会进日志

            headers.Add((lower, value));
        }
        return null;
    }

    /// <summary>审计用的头名清单——**只记名、不记值**（Authorization 的值不得入日志，ADR-0023 §5）。</summary>
    private static string HeaderNamesForAudit(List<(string Name, string Value)> headers)
    {
        if (headers.Count == 0) return "";
        var names = new string[headers.Count];
        for (var i = 0; i < headers.Count; i++) names[i] = headers[i].Name;
        return $" hdr=[{string.Join(",", names)}]";
    }

    /// <summary>读流并封顶：超过 cap 抛特定标记（调用方转 2005）。</summary>
    private static async Task<byte[]> ReadCappedAsync(System.IO.Stream stream, int cap)
    {
        using var ms = new System.IO.MemoryStream();
        var buf = new byte[16 * 1024];
        while (true)
        {
            var n = await stream.ReadAsync(buf.AsMemory(0, buf.Length)).ConfigureAwait(false);
            if (n <= 0) return ms.ToArray();
            if (ms.Length + n > cap)
                throw new HttpTooLargeException();
            ms.Write(buf, 0, n);
        }
    }

    private sealed class HttpTooLargeException : Exception { }

    /// <summary>SSRF 卫兵：返回拒绝原因（null = 放行）。</summary>
    private static string? GuardBlockedHost(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https")) return $"scheme {uri.Scheme}";
        // 字面 IP 直判（不经解析——真实 Dns.GetHostAddresses 对字面 IP 也是原样返回）
        if (System.Net.IPAddress.TryParse(uri.Host, out var literal))
            return IsDeniedIp(literal) ? $"地址 {literal} 在出站黑名单" : null;

        System.Net.IPAddress[] addrs;
        try
        {
            var resolve = DnsResolverOverride ?? System.Net.Dns.GetHostAddresses;
            addrs = resolve(uri.Host);
        }
        catch { return "dns 解析失败"; }
        foreach (var a in addrs)
            if (IsDeniedIp(a)) return $"地址 {a} 在出站黑名单";
        return null;
    }

    /// <summary>黑名单判定（ADR-0023 §1）：环回/私网/链路本地（含云元数据）/未指定。</summary>
    private static bool IsDeniedIp(System.Net.IPAddress raw)
    {
        var a = raw.IsIPv4MappedToIPv6 ? raw.MapToIPv4() : raw;
        if (System.Net.IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes();
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return b[0] == 0                                            // 0.0.0.0/8
                || b[0] == 10                                           // 10/8
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)            // 172.16/12
                || (b[0] == 192 && b[1] == 168)                         // 192.168/16
                || (b[0] == 169 && b[1] == 254);                        // 链路本地（含 169.254.169.254 元数据）
        }
        return a.IsIPv6LinkLocal
            || a.IsIPv6SiteLocal
            || (b[0] & 0xFE) == 0xFC;                                   // fc00::/7 唯一本地
    }
}
