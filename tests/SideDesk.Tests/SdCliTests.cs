using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SideDesk.Cli;
using SideDesk.Services.Commands;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// sd CLI（ADR-0031 P3，#399）：SdCli.Run 的参数分支与退出码；对真 HTTP 端点（空闲端口）
/// 的 list/describe/invoke 全链路；宿主不可达的错误路径。
/// </summary>
public class SdCliTests : IDisposable
{
    private readonly CommandBus _bus = new();
    private readonly CommandBusHttpService _service;
    private readonly int _port;
    private readonly string _baseUrl;

    public SdCliTests()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();

        _service = new CommandBusHttpService(_bus);
        _service.Start(_port);
        _baseUrl = $"http://127.0.0.1:{_port}";

        var registry = _bus.CreateRegistry("cli-demo", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[]
        {
            new CommandDeclaration("hello", "say hello",
                (_, _) => Task.FromResult<object?>("hello-cli")),
        });
    }

    public void Dispose()
    {
        _service.Stop();
        _bus.RemoveProvider("cli-demo");
    }

    [Fact]
    public void List_prints_full_names()
    {
        var (stdout, stderr, exit) = RunCli("list");

        Assert.Equal(0, exit);
        Assert.Contains("cli-demo.hello", stdout);
    }

    [Fact]
    public void Describe_prints_json()
    {
        var (stdout, _, exit) = RunCli("describe", "cli-demo.hello");

        Assert.Equal(0, exit);
        Assert.Contains("\"name\": \"cli-demo.hello\"", stdout);
    }

    [Fact]
    public void Invoke_roundtrip_with_params()
    {
        var (stdout, _, exit) = RunCli("invoke", "cli-demo.hello", "--params", "{\"who\":\"sd\"}");

        Assert.Equal(0, exit);
        Assert.Contains("hello-cli", stdout);
    }

    [Fact]
    public void Invoke_unknown_command_exits_3()
    {
        var (_, stderr, exit) = RunCli("invoke", "nobody.nope");

        Assert.Equal(3, exit);
        Assert.Contains("-32601", stderr);
    }

    [Fact]
    public void Invalid_params_exits_2()
    {
        var (_, stderr, exit) = RunCli("invoke", "cli-demo.hello", "--params", "{not-json");

        Assert.Equal(2, exit);
        Assert.Contains("not valid JSON", stderr);
    }

    [Fact]
    public void Unreachable_host_exits_1_with_hint()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SdCli.Run(new[] { "list" }, stdout, stderr, "http://127.0.0.1:1");
        var errText = stderr.ToString();

        Assert.Equal(1, exit);
        Assert.Contains("not reachable", errText);
        Assert.Contains("SIDESK_BUS_PORT", errText);
    }

    [Fact]
    public void Usage_and_bad_args()
    {
        var (stdout, _, exit) = RunCli("help");
        Assert.Equal(0, exit);
        Assert.Contains("sd list", stdout);

        var (_, stderr, usageExit) = RunCli("wat");
        Assert.Equal(2, usageExit);
        Assert.Contains("usage", stderr);
    }

    private (string Stdout, string Stderr, int Exit) RunCli(params string[] args)
    {
        string? baseUrl = null;
        if (args.Length > 0 && args[^1].StartsWith("http://", StringComparison.Ordinal))
        {
            baseUrl = args[^1];
            args = args[..^1];
        }
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = SdCli.Run(args, stdout, stderr, baseUrl ?? _baseUrl);
        return (stdout.ToString(), stderr.ToString(), exit);
    }
}
