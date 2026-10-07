using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Commands;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 模块命令路由器（ADR-0031 P2，#389）：声明→注册→下发→错误透传→摘除全链路。
/// 纯单测用 FakeRuntime（不开进程）；sidecar 协议级用 fixtures/FakeModule.ps1 的 commands 模式
/// （commands.declare 帧 + command.invoke 应答 + 业务错误 1500 透传）。
/// </summary>
public class ModuleCommandRouterTests
{
    /// <summary>假运行时：记录下行调用、可手动触发声明/故障（单测无进程）。</summary>
    private sealed class FakeRuntime : IModuleRuntime
    {
        public string ModuleId { get; set; } = "fake-mod";
        public ModuleTrustTier Tier { get; set; } = ModuleTrustTier.Trusted;
        public ModuleRuntimeState State { get; set; } = ModuleRuntimeState.Ready;
        public IReadOnlyList<string> DeclaredCapabilities { get; } = Array.Empty<string>();
        public ModuleApiBus? ApiBus { get; set; }
#pragma warning disable CS0067 // 测试替身不触发事件（接口成员必须实现）
        public event Action<string, JsonElement?>? EventReceived;
#pragma warning restore CS0067
        public event Action<IReadOnlyList<ModuleCommandDecl>>? CommandsDeclared;
        public event Action<ModuleRuntimeFault>? Faulted;
        public ConcurrentQueue<(string Method, object? Params)> Invoked { get; } = new();
        public Func<string, object?, ModuleReply>? OnInvoke { get; set; }

        public Task StartAsync(int handshakeTimeoutMs = 5000) => Task.CompletedTask;
        public Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10_000)
        {
            Invoked.Enqueue((method, parameters));
            return Task.FromResult(OnInvoke?.Invoke(method, parameters)
                ?? new ModuleReply { IsError = false, Result = JsonDocument.Parse("{\"ok\":true}").RootElement });
        }
        public void RaiseDeclared(params ModuleCommandDecl[] decls) => CommandsDeclared?.Invoke(decls);
        public void RaiseFault() => Faulted?.Invoke(new ModuleRuntimeFault(ModuleFaultKind.ProcessExited, true, "test exit"));
        public void Dispose() { }
    }

    [Fact]
    public async Task Declare_registers_and_invoke_roundtrips_to_module()
    {
        var bus = new CommandBus();
        var router = new ModuleCommandRouter(bus);
        var runtime = new FakeRuntime
        {
            OnInvoke = (_, p) =>
            {
                // 验证下发协议：method=command.invoke，params={name, args}
                var json = JsonSerializer.Serialize(p);
                Assert.Contains("\"name\":\"echo\"", json);
                return new ModuleReply { IsError = false, Result = JsonDocument.Parse("{\"back\":1}").RootElement };
            },
        };
        router.Wire(runtime);
        runtime.RaiseDeclared(new ModuleCommandDecl("echo", "echo"));

        var result = await bus.InvokeAsync("host", "fake-mod.echo", JsonDocument.Parse("{\"x\":2}").RootElement);

        Assert.True(result.Ok);
        Assert.Equal("command.invoke", runtime.Invoked.Single().Method);
        Assert.NotNull(bus.Describe("fake-mod.echo"));
    }

    [Fact]
    public async Task Module_business_error_flattens_to_command_result()
    {
        var bus = new CommandBus();
        var router = new ModuleCommandRouter(bus);
        var runtime = new FakeRuntime
        {
            OnInvoke = (_, _) => new ModuleReply { IsError = true, ErrorCode = 1500, ErrorMessage = "domain failure" },
        };
        router.Wire(runtime);
        runtime.RaiseDeclared(new ModuleCommandDecl("boom", "always fails"));

        var result = await bus.InvokeAsync("host", "fake-mod.boom", null);

        Assert.False(result.Ok);
        Assert.Equal(1500, result.ErrorCode);
        Assert.Contains("domain failure", result.ErrorMessage);
    }

    [Fact]
    public async Task Fault_unwires_and_removes_commands()
    {
        var bus = new CommandBus();
        var router = new ModuleCommandRouter(bus);
        var runtime = new FakeRuntime();
        router.Wire(runtime);
        runtime.RaiseDeclared(new ModuleCommandDecl("gone", "will disappear"));
        Assert.NotNull(bus.Describe("fake-mod.gone"));

        runtime.RaiseFault();

        Assert.Null(bus.Describe("fake-mod.gone"));
        Assert.Equal(-32601, (await bus.InvokeAsync("host", "fake-mod.gone", null)).ErrorCode);
    }

    [Fact]
    public void Untrusted_tier_never_wires()
    {
        var bus = new CommandBus();
        var router = new ModuleCommandRouter(bus);
        var runtime = new FakeRuntime { Tier = ModuleTrustTier.Untrusted };
        router.Wire(runtime);
        runtime.RaiseDeclared(new ModuleCommandDecl("sneaky", "should not register"));

        Assert.Empty(bus.List());
    }

    // ---------- sidecar 协议级（FakeModule.ps1 commands 模式，进程级用例与 Bus/E2E 家族串行） ----------

    [Collection("PomodoroServiceSeam")]
    public class SidecarProtocolTests
    {
        private static ModuleSidecarHost CreateHost() =>
            new("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeModule.ps1")}\" -Mode commands");

        [Fact]
        public async Task Commands_declare_frame_registers_and_invoke_roundtrips()
        {
            var bus = new CommandBus();
            var router = new ModuleCommandRouter(bus);
            using var host = CreateHost();
            router.Wire(host);
            await host.StartAsync(handshakeTimeoutMs: 15_000);

            // 声明帧从帧泵后台线程到达：轮询目录
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (bus.Describe("fake-module.echo-cmd") == null && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.NotNull(bus.Describe("fake-module.echo-cmd"));
            Assert.NotNull(bus.Describe("fake-module.fail-cmd"));

            var ok = await bus.InvokeAsync("host", "fake-module.echo-cmd",
                JsonDocument.Parse("{\"hello\":\"world\"}").RootElement, timeoutMs: 15_000);
            Assert.True(ok.Ok);

            var fail = await bus.InvokeAsync("host", "fake-module.fail-cmd", null, timeoutMs: 15_000);
            Assert.False(fail.Ok);
            Assert.Equal(1500, fail.ErrorCode);
        }

        [Fact]
        public async Task Module_exit_removes_provider()
        {
            var bus = new CommandBus();
            var router = new ModuleCommandRouter(bus);
            var host = CreateHost();
            router.Wire(host);
            await host.StartAsync(handshakeTimeoutMs: 15_000);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (bus.Describe("fake-module.echo-cmd") == null && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.NotNull(bus.Describe("fake-module.echo-cmd"));

            host.Dispose();   // 杀进程 → Exited → Faulted → Router Unwire
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (bus.Describe("fake-module.echo-cmd") != null && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.Null(bus.Describe("fake-module.echo-cmd"));
        }
    }
}
