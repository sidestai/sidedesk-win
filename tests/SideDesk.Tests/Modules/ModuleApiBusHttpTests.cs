using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// http.fetch 受限出站（ADR-0023）：SSRF 黑名单 / 硬上限 / 方法与授权闸——
/// HttpMessageHandler 与 DNS 经测试缝隙注入，**不打真网**。
/// 与生命周期测试同 Collection：HttpHandlerOverride/DnsResolverOverride 是静态接缝。
/// </summary>
[Collection("PomodoroServiceSeam")]
public class ModuleApiBusHttpTests : IDisposable
{
    private readonly string _authDir =
        Path.Combine(Path.GetTempPath(), "sd-http-test-" + Guid.NewGuid().ToString("N"));

    public ModuleApiBusHttpTests()
    {
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
        ModuleAuthorizationStore.Set("http-mod",
            ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "http.*" });
        ModuleApiBus.DnsResolverOverride = _ => new[] { IPAddress.Parse("93.184.216.34") };
        ModuleApiBus.HttpHandlerOverride = () => new FakeHandler(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new StringContent("hello", Encoding.UTF8, "text/plain"),
        });
    }

    public void Dispose()
    {
        ModuleAuthorizationStore.DirOverride = null;
        ModuleApiBus.DnsResolverOverride = null;
        ModuleApiBus.HttpHandlerOverride = null;
    }

    private static Task<ModuleApiBus.BusResult> InvokeAsync(string url, string? method = null, string? body = null)
    {
        var payload = new System.Collections.Generic.Dictionary<string, object?> { ["url"] = url };
        if (method != null) payload["method"] = method;
        if (body != null) payload["body"] = body;
        return ModuleApiBus.Default.InvokeAsync("http-mod", new[] { "http.*" }, "http.fetch",
            JsonDocument.Parse(JsonSerializer.Serialize(payload)).RootElement);
    }

    /// <summary>带 <c>headers</c> 参数的调用（#850）。</summary>
    private static Task<ModuleApiBus.BusResult> InvokeWithHeadersAsync(
        string url, string? method = null, string? body = null,
        System.Collections.Generic.Dictionary<string, string>? headers = null)
    {
        var payload = new System.Collections.Generic.Dictionary<string, object?> { ["url"] = url };
        if (method != null) payload["method"] = method;
        if (body != null) payload["body"] = body;
        if (headers != null) payload["headers"] = headers;
        return ModuleApiBus.Default.InvokeAsync("http-mod", new[] { "http.*" }, "http.fetch",
            JsonDocument.Parse(JsonSerializer.Serialize(payload)).RootElement);
    }

    [Theory]
    [InlineData("http://127.0.0.1:9/x")]        // 环回字面 IP
    [InlineData("http://localhost/x")]           // localhost 主机名
    [InlineData("ftp://example.com/x")]          // 非法 scheme
    [InlineData("not-a-url")]                    // 非绝对 URL
    public async Task SSRF黑名单_环回与非法一律拒(string url)
    {
        ModuleApiBus.DnsResolverOverride = host =>
            host == "localhost" ? new[] { IPAddress.Loopback } : new[] { IPAddress.Parse("93.184.216.34") };
        var r = await InvokeAsync(url);
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
    }

    [Theory]
    [InlineData("10.0.0.5")]          // 私网 10/8
    [InlineData("172.16.1.1")]        // 私网 172.16/12
    [InlineData("192.168.1.1")]       // 私网 192.168/16
    [InlineData("169.254.169.254")]   // 链路本地（云元数据）
    public async Task SSRF黑名单_私网与元数据解析即拒(string ip)
    {
        ModuleApiBus.DnsResolverOverride = _ => new[] { IPAddress.Parse(ip) };
        var r = await InvokeAsync("http://intranet.example/");
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
    }

    [Fact]
    public async Task 公网放行_线上形状小写()
    {
        var r = await InvokeAsync("https://example.com/");
        Assert.True(r.Ok, r.ErrorMessage);
        var json = JsonSerializer.Serialize(r.Result!);
        Assert.Contains("\"status\":200", json);
        Assert.Contains("\"body\":\"hello\"", json);
        Assert.Contains("\"contentType\":\"text/plain\"", json);
    }

    [Fact]
    public async Task 仅GET与POST()
    {
        var r = await InvokeAsync("https://example.com/", method: "DELETE");
        Assert.False(r.Ok);
        Assert.Equal(2007, r.ErrorCode);
    }

    [Fact]
    public async Task 请求体超64KiB拒()
    {
        var r = await InvokeAsync("https://example.com/", method: "POST", body: new string('a', 70_000));
        Assert.False(r.Ok);
        Assert.Equal(2006, r.ErrorCode);
    }

    [Fact]
    public async Task 响应超2MiB拒()
    {
        ModuleApiBus.HttpHandlerOverride = () => new FakeHandler(new HttpResponseMessage
        {
            StatusCode = HttpStatusCode.OK,
            Content = new ByteArrayContent(new byte[3 * 1024 * 1024]),
        });
        var r = await InvokeAsync("https://example.com/");
        Assert.False(r.Ok);
        Assert.Equal(2005, r.ErrorCode);
    }

    [Fact]
    public async Task 未授权模块_2002在黑名单之前()
    {
        ModuleAuthorizationStore.Set("http-mod",
            ModuleAuthorizationStore.ModuleGrant.Denied, Array.Empty<string>());
        var r = await InvokeAsync("http://127.0.0.1:9/x");
        Assert.False(r.Ok);
        Assert.Equal(2002, r.ErrorCode);   // 授权闸优先——连黑名单都不必走
    }

    [Fact]
    public async Task 白名单头透传_Authorization与ContentType()
    {
        string? auth = null, contentType = null;
        ModuleApiBus.HttpHandlerOverride = () => new CapturingHandler(
            new HttpResponseMessage { StatusCode = HttpStatusCode.OK, Content = new StringContent("{}") },
            req =>
            {
                auth = req.Headers.Authorization?.ToString();
                contentType = req.Content?.Headers.ContentType?.MediaType;
            });

        var r = await InvokeWithHeadersAsync("https://example.com/v1/chat", method: "POST", body: "{}",
            headers: new() { ["Authorization"] = "Bearer sk-test", ["Content-Type"] = "application/json" });

        Assert.True(r.Ok, r.ErrorMessage);
        Assert.Equal("Bearer sk-test", auth);
        Assert.Equal("application/json", contentType);
    }

    [Fact]
    public async Task 白名单外的头拒2003()
    {
        var r = await InvokeWithHeadersAsync("https://example.com/", headers: new() { ["X-Evil"] = "1" });
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
        Assert.Contains("header_not_allowed", r.ErrorMessage);
    }

    [Fact]
    public async Task 头值含CRLF拒2003()
    {
        var r = await InvokeWithHeadersAsync("https://example.com/",
            headers: new() { ["Authorization"] = "Bearer x\r\nX-Injected: 1" });
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
    }

    [Fact]
    public async Task 头数量超上限拒2003()
    {
        var headers = new System.Collections.Generic.Dictionary<string, string>();
        for (var i = 0; i < 9; i++) headers[$"H{i}"] = "v";
        var r = await InvokeWithHeadersAsync("https://example.com/", headers: headers);
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
    }

    [Fact]
    public async Task 头值超4KiB拒2003()
    {
        var r = await InvokeWithHeadersAsync("https://example.com/",
            headers: new() { ["Authorization"] = new string('a', 5000) });
        Assert.False(r.Ok);
        Assert.Equal(2003, r.ErrorCode);
    }

    [Fact]
    public async Task 审计只记头名不记值()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "sd-http-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(logDir);
        SideDesk.Framework.RuntimeLog.DirOverride = logDir;
        try
        {
            await InvokeWithHeadersAsync("https://example.com/v1/chat", method: "POST", body: "{}",
                headers: new() { ["Authorization"] = "Bearer sk-secret-value" });

            var log = File.ReadAllText(SideDesk.Framework.RuntimeLog.FilePath);
            Assert.Contains("hdr=[authorization]", log);
            Assert.DoesNotContain("sk-secret-value", log);
        }
        finally
        {
            SideDesk.Framework.RuntimeLog.DirOverride = null;
            Directory.Delete(logDir, true);
        }
    }

    private sealed class FakeHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri != null && request.RequestUri.Host == "intranet.example")
                throw new HttpRequestException("不应发起连接（DNS/黑名单应在发送前拒绝）");
            return Task.FromResult(response);
        }
    }

    private sealed class CapturingHandler(HttpResponseMessage response, Action<HttpRequestMessage> capture)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            capture(request);
            return Task.FromResult(response);
        }
    }
}
