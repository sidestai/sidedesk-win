using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// WASM 沙箱（#286 / ADR-0026）行为钉。夹具一律用**内联 WAT** —— 沙箱的每条行为都能被一段
/// 十几行的 WAT 钉住，这是选 WASM 而不是"再造一个进程协议"的回报。
///
/// <para><b>测试里的两处刻意选择</b>：<c>OutBufferBytes</c> 调到 1 KiB —— 夹具的分配器是
/// 手动 bump、不调 <c>memory.grow</c>，默认的 64 KiB 响应缓冲会落到 1 页内存之外，
/// 变成一次越界 trap 而不是被测行为；WAT 里的 host 侧缓冲则刻意固定地址，
/// 好让"guest 自己发的请求"与"host 写进来的请求"不互相踩。</para>
///
/// <para>授权走 <see cref="ModuleAuthorizationStore.DirOverride"/>（与既有
/// <c>ModuleApiBusE2ETests</c> 同一接缝）：能力判据只有 <see cref="ModuleApiBus"/> 一处，
/// 沙箱层不另设一套。</para>
/// </summary>
public class WasmModuleHostTests : IDisposable
{
    private static readonly WasmLimits Limits = new() { OutBufferBytes = 1024 };

    private readonly string _authDir;

    public WasmModuleHostTests()
    {
        _authDir = Path.Combine(Path.GetTempPath(), "sidedesk-wasm-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
    }

    public void Dispose()
    {
        ModuleAuthorizationStore.DirOverride = null;
        try { Directory.Delete(_authDir, true); } catch { /* 清理失败不影响结论 */ }
    }

    // ---- WAT 夹具 ------------------------------------------------------------------

    /// <summary>手动 bump 分配器：不调 memory.grow，所以限额必须小到 1 页内存装得下。</summary>
    private const string Alloc = """
          (global $bump (mut i32) (i32.const 8192))
          (func (export "sideDesk_alloc") (param $n i32) (result i32)
            (local $p i32)
            (local.set $p (global.get $bump))
            (global.set $bump (i32.add (global.get $bump) (i32.add (local.get $n) (i32.const 8))))
            (local.get $p))

    """;

    private const string InvokeParams = """(param $a i32) (param $b i32) (param $c i32) (param $d i32) (result i32)""";

    /// <summary>只回一个固定 result 的模块（不发起能力请求）。</summary>
    private static string EchoWat(string resultJson)
    {
        var payload = "{\"v\":1,\"id\":\"g1\",\"result\":" + resultJson + "}";
        return "(module\n"
             + "  (memory (export \"memory\") 1)\n"
             + Alloc
             + "  (data (i32.const 1024) \"" + Escape(payload) + "\")\n"
             + "  (func (export \"sideDesk_invoke\") " + InvokeParams + "\n"
             + "    (memory.copy (local.get $c) (i32.const 1024) (i32.const " + payload.Length + "))\n"
             + "    (i32.const " + payload.Length + "))\n"
             + ")\n";
    }

    /// <summary>先向宿主发一次能力请求、再回固定 result 的模块（判据落在 ModuleApiBus）。</summary>
    private static string RequestWat(string method, string resultJson = "{\"guest\":true}")
    {
        var req = "{\"v\":1,\"id\":\"g1\",\"method\":\"" + method + "\",\"params\":{}}";
        var resp = "{\"v\":1,\"id\":\"g1\",\"result\":" + resultJson + "}";
        return "(module\n"
             + "  (import \"sideDesk\" \"request\" (func $req (param i32 i32 i32 i32) (result i32)))\n"
             + "  (memory (export \"memory\") 1)\n"
             + Alloc
             + "  (data (i32.const 1024) \"" + Escape(req) + "\")\n"
             + "  (data (i32.const 2048) \"" + Escape(resp) + "\")\n"
             + "  (func (export \"sideDesk_invoke\") " + InvokeParams + "\n"
             + "    (drop (call $req (i32.const 1024) (i32.const " + req.Length + ")"
             + " (i32.const 3072) (i32.const 1024)))\n"
             + "    (memory.copy (local.get $c) (i32.const 2048) (i32.const " + resp.Length + "))\n"
             + "    (i32.const " + resp.Length + "))\n"
             + ")\n";
    }

    /// <summary>回非法载荷的模块（验证 AbiViolation 而不是漏出裸 JsonException）。</summary>
    private static string GarbageWat(string payload)
        => "(module\n"
         + "  (memory (export \"memory\") 1)\n"
         + Alloc
         + "  (data (i32.const 1024) \"" + Escape(payload) + "\")\n"
         + "  (func (export \"sideDesk_invoke\") " + InvokeParams + "\n"
         + "    (memory.copy (local.get $c) (i32.const 1024) (i32.const " + payload.Length + "))\n"
         + "    (i32.const " + payload.Length + "))\n"
         + ")\n";

    /// <summary>执行期 trap（除零）的模块。</summary>
    private static string TrapWat()
        => "(module\n"
         + "  (memory (export \"memory\") 1)\n"
         + Alloc
         + "  (func (export \"sideDesk_invoke\") " + InvokeParams + "\n"
         + "    (drop (i32.div_s (i32.const 1) (i32.const 0)))\n"
         + "    (i32.const 0))\n"
         + ")\n";

    /// <summary>死循环的模块（只能靠 epoch 预算救）。</summary>
    private static string SpinWat()
        => "(module\n"
         + "  (memory (export \"memory\") 1)\n"
         + Alloc
         + "  (func (export \"sideDesk_invoke\") " + InvokeParams + "\n"
         + "    (loop $l (br $l))\n"
         + "    (i32.const 0))\n"
         + ")\n";

    /// <summary>缺 sideDesk_invoke 的模块。</summary>
    private static string NoEntryWat()
        => "(module\n  (memory (export \"memory\") 1)\n" + Alloc + ")\n";

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static WasmModuleHost Load(string id, string wat, params string[] declared)
        => WasmModuleHost.FromWat(id, wat, declared.Length == 0 ? null : declared, Limits);

    private static void Grant(string id, params string[] families)
        => ModuleAuthorizationStore.Set(id, ModuleAuthorizationStore.ModuleGrant.Granted, families);

    // ---- ABI 正向 ------------------------------------------------------------------

    [Fact]
    public async Task 合法模块_一次调用拿到result()
    {
        using var host = Load("t-echo", EchoWat("{\"ok\":true}"));
        host.Start();

        var reply = await host.InvokeAsync("test.anything", new { x = 1 });

        Assert.False(reply.IsError);
        Assert.True(reply.Result!.Value.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task 模块发起的能力请求_声明并授权后放行()
    {
        Grant("t-allow", "test.*");
        var calls = 0;
        var bus = new ModuleApiBus();
        bus.RegisterSync("test.echo", (_, _) => { calls++; return ModuleApiBus.BusResult.Success(new { ok = true }); });

        using var host = Load("t-allow", RequestWat("test.echo"), "test.*");
        host.ApiBus = bus;
        host.Start();
        var reply = await host.InvokeAsync("test.invoke", null);

        Assert.False(reply.IsError);
        Assert.True(reply.Result!.Value.GetProperty("guest").GetBoolean());
        Assert.Equal(1, calls);   // 能力实现确实被执行了一次
    }

    // ---- 能力判据只有一处 ----------------------------------------------------------

    [Fact]
    public async Task 能力未声明_宿主实现一次都不执行()
    {
        Grant("t-deny", "test.*");   // 请求方已授权，但**模块没声明** → 仍须被拒
        var calls = 0;
        var bus = new ModuleApiBus();
        bus.RegisterSync("test.echo", (_, _) => { calls++; return ModuleApiBus.BusResult.Success(); });

        using var host = Load("t-deny", RequestWat("test.echo"));   // 声明为空
        host.ApiBus = bus;
        host.Start();
        var reply = await host.InvokeAsync("test.invoke", null);

        Assert.False(reply.IsError);   // 模块自己没崩：它只是收了个 error 帧
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task 未授权_宿主实现一次都不执行()
    {
        var calls = 0;
        var bus = new ModuleApiBus();
        bus.RegisterSync("test.echo", (_, _) => { calls++; return ModuleApiBus.BusResult.Success(); });

        using var host = Load("t-unauth", RequestWat("test.echo"), "test.*");   // 声明了，但没授权
        host.ApiBus = bus;
        host.Start();
        var reply = await host.InvokeAsync("test.invoke", null);

        Assert.False(reply.IsError);
        Assert.Equal(0, calls);   // fail-closed：无授权记录 = 恒拒
    }

    // ---- 两轴失败分类 --------------------------------------------------------------

    [Fact]
    public async Task trap_归类Trapped_且实例不因此失效()
    {
        using var host = Load("t-trap", TrapWat());
        host.Start();

        var ex = await Assert.ThrowsAsync<ModuleSandboxException>(() => host.InvokeAsync("x", null));
        Assert.Equal(WasmFailureKind.Trapped, ex.Kind);
        Assert.Equal("IntegerDivisionByZero", ex.TrapCode);
        Assert.False(ex.Recoverable);   // 确定性 bug：退避重试只会重复

        // 边界失败不污染后续调用：deadline 已复位，第二次调用照常
        var second = await Assert.ThrowsAsync<ModuleSandboxException>(() => host.InvokeAsync("x", null));
        Assert.Equal("IntegerDivisionByZero", second.TrapCode);
    }

    [Fact]
    public async Task 死循环_归BudgetExhausted()
    {
        using var host = Load("t-spin", SpinWat());
        host.Start();

        var ex = await Assert.ThrowsAsync<ModuleSandboxException>(
            () => host.InvokeAsync("x", null, timeoutMs: 200));

        Assert.Equal(WasmFailureKind.BudgetExhausted, ex.Kind);
        Assert.Equal("Interrupt", ex.TrapCode);
        Assert.True(ex.Recoverable);   // 墙钟预算：负载高时重试可能即过
    }

    [Fact]
    public async Task 响应非JSON_归AbiViolation而不是漏出JsonException()
    {
        using var host = Load("t-garbage", GarbageWat("not-json-at-all"));
        host.Start();

        var ex = await Assert.ThrowsAsync<ModuleSandboxException>(() => host.InvokeAsync("x", null));

        Assert.Equal(WasmFailureKind.AbiViolation, ex.Kind);
    }

    [Fact]
    public void 缺入口导出_启动即报ExportMissing()
    {
        using var host = Load("t-noentry", NoEntryWat());

        var ex = Assert.Throws<ModuleSandboxException>(host.Start);

        Assert.Equal(WasmFailureKind.ExportMissing, ex.Kind);
        Assert.Contains("sideDesk_invoke", ex.Message);
        Assert.False(host.IsStarted);   // 启动失败不留半开状态
    }

    [Fact]
    public void 非法字节_载入即报ModuleInvalid()
    {
        var ex = Assert.Throws<ModuleSandboxException>(
            () => WasmModuleHost.FromBytes("t-bad", Encoding.UTF8.GetBytes("这不是 WASM")));

        Assert.Equal(WasmFailureKind.ModuleInvalid, ex.Kind);
    }

    [Fact]
    public async Task 未启动就调用_报ModuleInvalid()
    {
        using var host = Load("t-nostart", EchoWat("{}"));

        // GetAwaiter().GetResult() 不包 AggregateException —— 它直接抛原异常
        var ex = await Assert.ThrowsAsync<ModuleSandboxException>(() => host.InvokeAsync("x", null));

        Assert.Equal(WasmFailureKind.ModuleInvalid, ex.Kind);
    }
}
