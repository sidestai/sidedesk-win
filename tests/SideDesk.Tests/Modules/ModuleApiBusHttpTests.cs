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
}
