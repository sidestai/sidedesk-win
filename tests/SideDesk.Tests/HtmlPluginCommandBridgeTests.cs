using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Services.Commands;
using SideDesk.Services.Modules;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// HTML 插件命令桥（ADR-0031 P2，#389）：权限门禁、声明→注册→下行→回包全链路（假 dispatch 委托，
/// 不开真 WebView2）、JS 失败翻译、Reset/Dispose 终态与可复用语义、横向调用（插件作为调用方）。
/// </summary>
public class HtmlPluginCommandBridgeTests
{
    private static PluginConfig Config(bool withPermission) => new()
    {
        Id = "demo-plugin",
        Permissions = withPermission ? new List<string> { "commands" } : new List<string>(),
    };

    /// <summary>假 dispatch：从下行走势脚本解析 callId，模拟 JS handler 回包 respond（HoldRespond=true 时只记录不回包）。</summary>
    private sealed class FakeScriptDispatcher
    {
        public HtmlPluginCommandBridge? Bridge;
        public List<string> Scripts { get; } = new();
        public bool HoldRespond { get; set; }
        public Func<string, JsonElement?, (bool ok, object? result, string? error)> OnCall { get; set; }
            = (_, args) => (true, new { pong = true }, null);

        public Task DispatchAsync(string script)
        {
            lock (Scripts) Scripts.Add(script);
            if (HoldRespond) return Task.CompletedTask;
            // window.sideDesk.__sdCommandCall('c1',"name",{...} 或 null)
            var m = System.Text.RegularExpressions.Regex.Match(script,
                @"__sdCommandCall\('(c\d+)',""([^""]+)"",(.*)\)\s*$");
            if (!m.Success) return Task.CompletedTask;
            var callId = m.Groups[1].Value;
            var name = m.Groups[2].Value;
            var argsLiteral = m.Groups[3].Value;
            JsonElement? args = argsLiteral == "null" ? null : JsonDocument.Parse(argsLiteral).RootElement;
            var (ok, result, error) = OnCall(name, args);
            Bridge!.HandleRespond(JObject.FromObject(ok
                ? new { callId, ok = true, result }
                : new { callId, ok = false, error = new { message = error ?? "handler failed" } }));
            return Task.CompletedTask;
        }
    }

    private static (CommandBus Bus, HtmlPluginCommandBridge Bridge, FakeScriptDispatcher Dispatcher) Create(bool permission = true)
    {
        var bus = new CommandBus();
        var dispatcher = new FakeScriptDispatcher();
        var bridge = new HtmlPluginCommandBridge("demo-plugin", bus, dispatcher.DispatchAsync);
        dispatcher.Bridge = bridge;
        var config = Config(permission);
        bridge.HandleDeclare(config, JObject.FromObject(new
        {
            commands = new object[] { new { name = "echo", description = "echo back" } },
        }));
        return (bus, bridge, dispatcher);
    }

    [Fact]
    public void Declare_without_permission_rejected()
    {
        var bus = new CommandBus();
        var bridge = new HtmlPluginCommandBridge("demo-plugin", bus, _ => Task.CompletedTask);

        var accepted = bridge.HandleDeclare(Config(withPermission: false),
            JObject.FromObject(new { commands = new object[] { new { name = "x" } } }));

        Assert.False(accepted);
        Assert.Empty(bus.List());
    }

    [Fact]
    public async Task Invoke_roundtrips_through_script_and_respond()
    {
        var (bus, bridge, dispatcher) = Create();
        dispatcher.OnCall = (_, _) => (true, new { pong = "hello-1" }, null);

        var result = await bus.InvokeAsync("host", "demo-plugin.echo",
            JsonDocument.Parse("{\"hello\":1}").RootElement);

        Assert.True(result.Ok);
        Assert.Contains("hello-1", result.Result?.ToString());
        lock (dispatcher.Scripts)
        {
            Assert.Single(dispatcher.Scripts);
            Assert.Contains("__sdCommandCall('c1',\"echo\"", dispatcher.Scripts[0]);
        }
    }

    [Fact]
    public async Task Js_handler_failure_translates_to_handler_error()
    {
        var (bus, bridge, dispatcher) = Create();
        dispatcher.OnCall = (_, _) => (false, null, "bad handler");

        var result = await bus.InvokeAsync("host", "demo-plugin.echo", null);

        Assert.False(result.Ok);
        Assert.Equal(-32603, result.ErrorCode);
        Assert.Contains("bad handler", result.ErrorMessage);
    }

    [Fact]
    public async Task Dispose_completes_hanging_pending_and_removes_provider()
    {
        var (bus, bridge, dispatcher) = Create();
        dispatcher.HoldRespond = true;   // JS 永不回包：调用停在 pending（dispatch 已完成）

        var invokeTask = bus.InvokeAsync("host", "demo-plugin.echo", null, timeoutMs: 60_000);
        await Task.Delay(100);   // 让调用进入 pending

        Assert.False(invokeTask.IsCompleted);
        bridge.Dispose();

        var result = await invokeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(result.Ok);
        Assert.Empty(bus.List());
    }

    [Fact]
    public void Reset_removes_provider_but_bridge_stays_reusable()
    {
        var bus = new CommandBus();
        var bridge = new HtmlPluginCommandBridge("demo-plugin", bus, _ => Task.CompletedTask);
        bridge.HandleDeclare(Config(true),
            JObject.FromObject(new { commands = new object[] { new { name = "echo" } } }));
        Assert.NotNull(bus.Describe("demo-plugin.echo"));

        bridge.Reset();
        Assert.Null(bus.Describe("demo-plugin.echo"));

        // 复用语义（导航重建后重新声明）：目录恢复
        bridge.HandleDeclare(Config(true),
            JObject.FromObject(new { commands = new object[] { new { name = "echo2" } } }));
        Assert.NotNull(bus.Describe("demo-plugin.echo2"));
    }

    [Fact]
    public async Task Plugin_invokes_other_provider_via_bridge()
    {
        var (bus, bridge, dispatcher) = Create();
        // 另一个 provider（native）注册 ping
        var other = bus.CreateRegistry("native-mod", CommandProviderKind.Native, ModuleTrustTier.Trusted);
        other.Declare(new[] { new CommandDeclaration("ping", "ping",
            (_, _) => Task.FromResult<object?>(System.Text.Json.JsonSerializer.SerializeToElement(new { pong = true }))) });

        (bool ok, JToken? data, JObject? error)? captured = null;
        var gate = new TaskCompletionSource<bool>();
        bridge.HandleInvoke(JObject.FromObject(new { command = "native-mod.ping", args = (object?)null }),
            (ok, data, error) => { captured = (ok, data, error); gate.SetResult(true); });

        Assert.True(await gate.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(captured!.Value.ok);
        Assert.NotNull(captured.Value.data);
        Assert.Contains("pong", captured.Value.data!.ToString());
    }

    [Fact]
    public void Late_respond_is_dropped_silently()
    {
        var bus = new CommandBus();
        var bridge = new HtmlPluginCommandBridge("demo-plugin", bus, _ => Task.CompletedTask);
        bridge.HandleDeclare(Config(true),
            JObject.FromObject(new { commands = new object[] { new { name = "echo" } } }));

        // 未知 callId 的迟到回包：不抛、不炸
        bridge.HandleRespond(JObject.FromObject(new { callId = "c999", ok = true, result = new { late = true } }));
    }
}
