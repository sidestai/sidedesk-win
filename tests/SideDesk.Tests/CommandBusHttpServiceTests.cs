using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using SideDesk.Services.Commands;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 命令总线 HTTP 端点（ADR-0031 P3，#399）：目录/describe/invoke 三路由的线上契约。
/// 真 HttpListener（空闲端口）+ HttpClient——与 sd.exe 走同一 HTTP 面。
/// </summary>
public class CommandBusHttpServiceTests : IDisposable
{
    private readonly CommandBus _bus = new();
    private readonly CommandBusHttpService _service = null!;
    private readonly HttpClient _http = new();
    private readonly int _port;

    public CommandBusHttpServiceTests()
    {
        _port = GetFreePort();
        var service = new CommandBusHttpService(_bus);
        service.Start(_port);
        _service = service;

        var registry = _bus.CreateRegistry("demo-mod", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[]
        {
            new CommandDeclaration("echo", "echo args",
                (args, _) => Task.FromResult<object?>(args)),
            new CommandDeclaration("boom", "always fails",
                (_, _) => throw new InvalidOperationException("kaput")),
        });
    }

    public void Dispose()
    {
        _service.Stop();
        _http.Dispose();
        _bus.RemoveProvider("demo-mod");
    }

    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task List_returns_full_names_and_metadata()
    {
        var json = await _http.GetStringAsync($"http://127.0.0.1:{_port}/commands");

        Assert.Contains("demo-mod.echo", json);
        Assert.Contains("demo-mod.boom", json);
        Assert.Contains("native", json);
        Assert.Contains("echo args", json);
    }

    [Fact]
    public async Task Describe_single_and_404()
    {
        var ok = await _http.GetStringAsync($"http://127.0.0.1:{_port}/commands/demo-mod.echo");
        Assert.Contains("\"name\":\"demo-mod.echo\"", ok);

        var missing = await _http.GetAsync($"http://127.0.0.1:{_port}/commands/nobody.nope");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("command_not_found", await missing.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Invoke_roundtrip_and_error_semantics()
    {
        using var content = new StringContent("{\"x\":1}", Encoding.UTF8, "application/json");
        var ok = await _http.PostAsync($"http://127.0.0.1:{_port}/commands/demo-mod.echo/invoke", content);
        var okBody = await ok.Content.ReadAsStringAsync();
        Assert.Contains("\"ok\":true", okBody);
        Assert.Contains("\"x\":1", okBody);

        // 未知命令：200 + ok=false + -32601（调用层错误语义不升格为 HTTP 4xx/5xx）
        var missing = await _http.PostAsync($"http://127.0.0.1:{_port}/commands/nobody.nope/invoke",
            new StringContent("null", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        Assert.Contains("-32601", await missing.Content.ReadAsStringAsync());

        // handler 异常 → -32603
        var fail = await _http.PostAsync($"http://127.0.0.1:{_port}/commands/demo-mod.boom/invoke",
            new StringContent("null", Encoding.UTF8, "application/json"));
        var failBody = await fail.Content.ReadAsStringAsync();
        Assert.Contains("-32603", failBody);
        Assert.Contains("kaput", failBody);
    }

    [Fact]
    public async Task Invalid_body_is_400_and_empty_body_is_null_args()
    {
        var bad = await _http.PostAsync($"http://127.0.0.1:{_port}/commands/demo-mod.echo/invoke",
            new StringContent("not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // 空 body = null 参数：echo(null) 原样回 null
        var empty = await _http.PostAsync($"http://127.0.0.1:{_port}/commands/demo-mod.echo/invoke",
            new StringContent("", Encoding.UTF8, "application/json"));
        Assert.Contains("\"ok\":true", await empty.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unknown_route_is_404()
    {
        var res = await _http.GetAsync($"http://127.0.0.1:{_port}/other");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }
}
