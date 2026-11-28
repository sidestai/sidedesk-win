using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services.Commands;

/// <summary>
/// 命令总线 HTTP 端点（ADR-0031 P3，#399）：把 <see cref="CommandBus"/> 目录与调用暴露在
/// 127.0.0.1（回环原始套接字，与 HttpServerService 同款零依赖），供 sd.exe CLI / 脚本 / 外部工具
/// 查询与调用——**管理查询面**，与 McpServerService（MCP 协议面，供 AI）分立。
///
/// <para>路由：GET /commands（目录）、GET /commands/{name}（单条）、POST /commands/{name}/invoke
/// （调用，callerId 固定 <c>cli</c>）。仅绑回环；不鉴权（本机调试面，与 19191/19192 同口径）。</para>
///
/// <para>端口：RuntimeConfig <c>bus.port</c>（env SIDESK_BUS_PORT &gt; runtime-config.json &gt; 默认 19193）。
/// 启动失败（端口占用等）记日志不阻断宿主（与 HttpServerService 同容错）。</para>
/// </summary>
public sealed class CommandBusHttpService
{
    /// <summary>CLI 调用方在审计里的固定 id（CLI 不是命令提供方，仅用于记账归属）。</summary>
    public const string CliCallerId = "cli";

    private const string Host = "127.0.0.1";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly CommandBus _bus;
    private LoopbackHttpListener? _listener;
    private CancellationTokenSource? _cts;
    private volatile bool _running;

    /// <summary>是否正在监听。</summary>
    public bool IsRunning => _running;

    /// <summary>当前监听端口（未启动时为 0）。</summary>
    public int CurrentPort { get; private set; }

    internal CommandBusHttpService(CommandBus bus) => _bus = bus;

    /// <summary>启动监听（幂等）。失败记日志不抛（端口被占等——宿主不受影响）。</summary>
    public void Start(int port)
    {
        if (_running && CurrentPort == port) return;
        Stop();
        try
        {
            _listener = new LoopbackHttpListener();
            _listener.Prefixes.Add($"http://{Host}:{port}/");
            _listener.Start();
            _cts = new CancellationTokenSource();
            CurrentPort = port;
            _running = true;
            Framework.RuntimeLog.Info("Commands", $"[bus-http] listening on http://{Host}:{port}/");
            _ = AcceptLoopAsync(_cts.Token);
        }
        catch (Exception ex)
        {
            _running = false;
            CurrentPort = 0;
            Framework.RuntimeLog.Warn("Commands", $"[bus-http] start failed on {port}: {ex.Message}");
        }
    }

    /// <summary>停止监听（幂等）。</summary>
    public void Stop()
    {
        _running = false;
        CurrentPort = 0;
        try { _cts?.Cancel(); } catch { } // 静默: 清理类操作幂等，失败无需上报
        try { _listener?.Stop(); } catch { } // 静默: 清理类操作幂等，失败无需上报
        _cts?.Dispose();
        _cts = null;
        _listener = null;
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        var listener = _listener!;
        while (!token.IsCancellationRequested)
        {
            LoopbackHttpContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) { break; } // 静默: Stop() 关闭监听触发的 GetContextAsync 异常，正常退出路径

            _ = Task.Run(() => HandleAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleAsync(LoopbackHttpContext ctx)
    {
        try
        {
            var path = Uri.UnescapeDataString(ctx.Request.Url?.AbsolutePath ?? "/");
            var method = ctx.Request.HttpMethod;

            // GET /commands —— 目录（与 describe 同一 DTO 形状：name=全名、kind/tier 小写字符串）
            if (method == "GET" && path == "/commands")
            {
                var items = _bus.List().Select(SerializeDescriptor).ToList();
                await WriteJsonAsync(ctx, 200, "[" + string.Join(",", items) + "]").ConfigureAwait(false);
                return;
            }

            // GET|POST /commands/{name}（name = provider.command，全名本身即合法 URL 段）
            if (path.StartsWith("/commands/", StringComparison.Ordinal) && path.Length > "/commands/".Length)
            {
                var name = path["/commands/".Length..];
                if (method == "GET")
                {
                    var descriptor = _bus.Describe(name);
                    if (descriptor == null)
                    {
                        await WriteJsonAsync(ctx, 404, "{\"error\":\"command_not_found\"}").ConfigureAwait(false);
                        return;
                    }
                    await WriteJsonAsync(ctx, 200, SerializeDescriptor(descriptor)).ConfigureAwait(false);
                    return;
                }
                if (method == "POST" && name.EndsWith("/invoke", StringComparison.Ordinal))
                {
                    var command = name[..^"/invoke".Length];
                    await HandleInvokeAsync(ctx, command).ConfigureAwait(false);
                    return;
                }
            }

            await WriteJsonAsync(ctx, 404, "{\"error\":\"not_found\"}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Commands", $"[bus-http] request error: {ex.Message}");
            try { await WriteJsonAsync(ctx, 500, "{\"error\":\"internal\"}").ConfigureAwait(false); }
            catch { } // 静默: 客户端已断连，写出响应失败无需上报
        }
    }

    private async Task HandleInvokeAsync(LoopbackHttpContext ctx, string command)
    {
        JsonElement? args;
        try
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync().ConfigureAwait(false);
            args = string.IsNullOrWhiteSpace(body) ? null : JsonDocument.Parse(body).RootElement;
        }
        catch (JsonException) // 静默: 请求体非法 JSON 已以 400 回显客户端，属正常协议面错误无需日志
        {
            await WriteJsonAsync(ctx, 400, "{\"error\":\"invalid_body\"}").ConfigureAwait(false);
            return;
        }

        var timeoutMs = 10_000;
        var q = ctx.Request.QueryString;
        if (int.TryParse(q.Get("timeoutMs"), out var t) && t is > 0 and <= 120_000) timeoutMs = t;

        var result = await _bus.InvokeAsync(CliCallerId, command, args, timeoutMs).ConfigureAwait(false);
        var payload = result.Ok
            ? JsonSerializer.Serialize(new { ok = true, result = result.Result }, JsonOpts)
            : JsonSerializer.Serialize(new { ok = false, errorCode = result.ErrorCode, errorMessage = result.ErrorMessage }, JsonOpts);
        await WriteJsonAsync(ctx, 200, payload).ConfigureAwait(false);
    }

    /// <summary>目录条目的线上形状（小写驼峰，ADR-0020；name 输出全名——调用方以此寻址）。</summary>
    private static string SerializeDescriptor(CommandDescriptor d) => JsonSerializer.Serialize(new
    {
        name = d.FullName,
        providerId = d.ProviderId,
        providerKind = d.ProviderKind.ToString().ToLowerInvariant(),
        tier = d.Tier.ToString().ToLowerInvariant(),
        description = d.Description,
        paramsSchema = d.ParamsSchema,
    }, JsonOpts);

    private static async Task WriteJsonAsync(LoopbackHttpContext ctx, int status, string json)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(json);
        await ctx.Response.OutputStream.WriteAsync(bytes.AsMemory(0, bytes.Length)).ConfigureAwait(false);
        ctx.Response.Close();
    }
}
