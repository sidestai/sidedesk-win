using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Commands;
using SideDesk.Services.Modules;
using Xunit;
using static SideDesk.Services.Commands.CommandBus;

namespace SideDesk.Tests;

/// <summary>
/// 统一命令总线（ADR-0031，#384 P1）核心语义：
/// 注册/整集替换/短名与保留前缀校验、未知命令、超时（4101）、互调环深度（4102）、
/// per-provider 并发上限（4103）、provider 注销终态（4104）、handler 异常翻译（-32603）。
/// 「走到终点必有终态」与 ModuleSidecarHost pending 表同一硬规则——每条用例都断言终态错误码。
/// </summary>
public class CommandBusTests
{
    private static CommandDeclaration Cmd(string name,
        Func<JsonElement?, CancellationToken, Task<object?>> handler,
        string description = "test command") =>
        new(name, description, handler);

    private static JsonElement? Args(string json) =>
        JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task Declare_and_invoke_roundtrip()
    {
        var bus = new CommandBus();
        var registry = bus.CreateRegistry("demo-a", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[]
        {
            Cmd("echo", (args, _) => Task.FromResult<object?>(args?.ToString())),
        });

        var result = await bus.InvokeAsync("host", "demo-a.echo", Args("{\"x\":1}"));

        Assert.True(result.Ok);
        Assert.Contains("\"x\":1", result.Result?.ToString());
        Assert.Single(bus.List());
        Assert.Equal("demo-a.echo", bus.List()[0].FullName);
        Assert.NotNull(bus.Describe("demo-a.echo"));
    }

    [Fact]
    public async Task Declare_replaces_whole_set()
    {
        var bus = new CommandBus();
        var registry = bus.CreateRegistry("demo-a", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[] { Cmd("old", (_, _) => Task.FromResult<object?>(1)) });
        registry.Declare(new[] { Cmd("new", (_, _) => Task.FromResult<object?>(2)) });

        Assert.Null(bus.Describe("demo-a.old"));
        Assert.NotNull(bus.Describe("demo-a.new"));
        Assert.Equal(-32601, (await bus.InvokeAsync("host", "demo-a.old", null)).ErrorCode);
    }

    [Fact]
    public void Invalid_names_and_reserved_prefix_rejected()
    {
        var bus = new CommandBus();
        // 冒充 host：CreateRegistry 拒绝（接线 bug 早暴露）
        Assert.Throws<ArgumentException>(() =>
            bus.CreateRegistry(CommandBus.HostProviderId, CommandProviderKind.Native, ModuleTrustTier.Trusted));
        // 非法 providerId
        Assert.Throws<ArgumentException>(() =>
            bus.CreateRegistry("Demo_A", CommandProviderKind.Native, ModuleTrustTier.Trusted));

        // 非法短名：Declare 不抛（不阻断其余命令），目录中不出现
        var registry = bus.CreateRegistry("demo-a", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[]
        {
            Cmd("BadName", (_, _) => Task.FromResult<object?>(1)),
            Cmd("ok-cmd", (_, _) => Task.FromResult<object?>(2)),
        });
        Assert.Null(bus.Describe("demo-a.BadName"));
        Assert.NotNull(bus.Describe("demo-a.ok-cmd"));
    }

    [Fact]
    public async Task Unknown_command_and_bad_fullname()
    {
        var bus = new CommandBus();
        Assert.Equal(-32601, (await bus.InvokeAsync("host", "nobody.nothing", null)).ErrorCode);
        Assert.Equal(-32601, (await bus.InvokeAsync("host", "no-dot", null)).ErrorCode);
        Assert.Equal(-32601, (await bus.InvokeAsync("host", "a.b.c", null)).ErrorCode);
    }

    [Fact]
    public async Task Timeout_yields_4101()
    {
        var bus = new CommandBus();
        var registry = bus.CreateRegistry("slow", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[] { Cmd("hang", async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null!;
        }) });

        var result = await bus.InvokeAsync("host", "slow.hang", null, timeoutMs: 200);

        Assert.False(result.Ok);
        Assert.Equal(4101, result.ErrorCode);
    }

    [Fact]
    public async Task Hop_cycle_yields_4102()
    {
        var bus = new CommandBus();
        var ra = bus.CreateRegistry("cyc-a", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        var rb = bus.CreateRegistry("cyc-b", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        // a.poke 调 b.poke，b.poke 调回 a.poke——环在深度上限被切断，错误逐层透传回顶层
        ra.Declare(new[] { Cmd("poke", async (_, _) =>
            await ra.InvokeAsync("cyc-b.poke", null, 10_000)) });
        rb.Declare(new[] { Cmd("poke", async (_, _) =>
            await rb.InvokeAsync("cyc-a.poke", null, 10_000)) });

        var result = await bus.InvokeAsync("host", "cyc-a.poke", null, timeoutMs: 10_000);

        Assert.False(result.Ok);
        Assert.Equal(4102, result.ErrorCode);
    }

    [Fact]
    public async Task Inflight_limit_yields_4103()
    {
        var bus = new CommandBus();
        var entered = new CountdownEvent(CommandBus.MaxInFlightPerProvider);
        var registry = bus.CreateRegistry("busy", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[] { Cmd("slow", async (_, token) =>
        {
            entered.Signal();
            await Task.Delay(Timeout.Infinite, token);
            return (object?)1;
        }) });

        // 占满 16 个在飞（短预算：断言 overflow 后收尾等待终态）
        var saturated = Enumerable.Range(0, CommandBus.MaxInFlightPerProvider)
            .Select(_ => bus.InvokeAsync("host", "busy.slow", null, timeoutMs: 2_000))
            .ToList();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "handler 未全部进入（占位失败）");

        var overflow = await bus.InvokeAsync("host", "busy.slow", null, timeoutMs: 60_000);

        Assert.False(overflow.Ok);
        Assert.Equal(4103, overflow.ErrorCode);

        // 占位调用各自拿到超时终态（不悬挂、不无终态）
        foreach (var r in await Task.WhenAll(saturated))
        {
            Assert.False(r.Ok);
            Assert.Equal(4101, r.ErrorCode);
        }
    }


    [Fact]
    public async Task Remove_provider_yields_4104_and_drops_commands()
    {
        var bus = new CommandBus();
        var registry = bus.CreateRegistry("doomed", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[] { Cmd("self-destruct", async (_, token) =>
        {
            bus.RemoveProvider("doomed");
            await Task.Delay(Timeout.Infinite, token);
            return null!;
        }) });

        var result = await bus.InvokeAsync("host", "doomed.self-destruct", null, timeoutMs: 10_000);

        Assert.False(result.Ok);
        Assert.Equal(4104, result.ErrorCode);
        Assert.Empty(bus.List());
        // 幂等：重复注销静默
        bus.RemoveProvider("doomed");
    }

    [Fact]
    public async Task Handler_exception_yields_minus_32603()
    {
        var bus = new CommandBus();
        var registry = bus.CreateRegistry("bad", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        registry.Declare(new[] { Cmd("throw", (_, _) => throw new InvalidOperationException("boom")) });

        var result = await bus.InvokeAsync("host", "bad.throw", null);

        Assert.False(result.Ok);
        Assert.Equal(-32603, result.ErrorCode);
        Assert.Contains("boom", result.ErrorMessage);
    }

    [Fact]
    public async Task Registry_invoke_carries_caller_identity()
    {
        var bus = new CommandBus();
        var ra = bus.CreateRegistry("side-a", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        var rb = bus.CreateRegistry("side-b", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        rb.Declare(new[] { Cmd("ping", (_, _) => Task.FromResult<object?>("pong")) });
        ra.Declare(new[] { Cmd("call-b", async (_, _) => await ra.InvokeAsync("side-b.ping", null)) });

        var result = await bus.InvokeAsync("host", "side-a.call-b", null);

        // 转发语义（flatten）：内层 CommandResult 直接透传，不逐层包装
        Assert.True(result.Ok);
        Assert.Equal("pong", result.Result);
    }
}
