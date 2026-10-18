using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

// =====================================================================================
// 失败投影（ADR-0027 §2.2）：两套后端异常 → 一条统一轴。轴二按后端如实分布，不拉平。
// =====================================================================================

public class ModuleFaultTests
{
    [Fact]
    public void 进程侧异常_种类与轴二原样透传_取证是stderr尾()
    {
        var ex = new ModuleSidecarException(SidecarFailureKind.Exited, "进程没了", recoverable: true, stderrTail: "line1\nline2");
        var f = ModuleFault.From(ex);
        Assert.Equal(ModuleFaultKind.ProcessExited, f.Kind);
        Assert.True(f.Recoverable);
        Assert.Contains("line2", f.Detail);
    }

    [Fact]
    public void 沙箱侧异常_种类与轴二原样透传_取证是trap码()
    {
        var ex = new ModuleSandboxException(WasmFailureKind.Trapped, "越界", recoverable: false, trapCode: "MemoryOutOfBounds");
        var f = ModuleFault.From(ex);
        Assert.Equal(ModuleFaultKind.Trapped, f.Kind);
        Assert.False(f.Recoverable);     // 沙箱里确定性失败占压倒多数（ADR-0026 §4）
        Assert.Equal("MemoryOutOfBounds", f.Detail);
    }

    [Fact]
    public void 预算耗尽_沙箱侧唯一的可恢复类()
    {
        var f = ModuleFault.From(new ModuleSandboxException(WasmFailureKind.BudgetExhausted, "epoch 截止", recoverable: true, trapCode: "Interrupt"));
        Assert.Equal(ModuleFaultKind.BudgetExhausted, f.Kind);
        Assert.True(f.Recoverable);
    }

    [Fact]
    public void 配额异常_投影为可恢复()
    {
        var f = ModuleFault.From(new ModuleRuntimeQuotaException(ModuleTrustTier.Untrusted, 4, 4));
        Assert.Equal(ModuleFaultKind.QuotaExceeded, f.Kind);
        Assert.True(f.Recoverable);      // 别人释放后就能建
    }

    [Fact]
    public void 未知异常_按协议破坏处理_不可恢复()
    {
        var f = ModuleFault.From(new InvalidOperationException("不认识的失败"));
        Assert.Equal(ModuleFaultKind.ProtocolViolation, f.Kind);
        Assert.False(f.Recoverable);     // 不认识的东西不该被自动重试（ADR-0018 §6 同处置）
    }
}

// =====================================================================================
// 运行时池（ADR-0027 §2.4）：配额 / 接线 / 统一释放 / 强类型取回
// =====================================================================================

[Collection("PomodoroServiceSeam")]
public class ModuleRuntimePoolTests : IDisposable
{
    private readonly string _authDir;

    public ModuleRuntimePoolTests()
    {
        _authDir = Path.Combine(Path.GetTempPath(), "sd-pool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
    }

    public void Dispose()
    {
        ModuleAuthorizationStore.DirOverride = null;
        try { Directory.Delete(_authDir, true); } catch { }
    }

    /// <summary>测试替身：不起进程、不起引擎 —— 池的记账与接线不需要真后端。</summary>
    private sealed class FakeRuntime : IModuleRuntime
    {
        public FakeRuntime(string id, ModuleTrustTier tier) { ModuleId = id; Tier = tier; }
        public string ModuleId { get; }
        public ModuleTrustTier Tier { get; }
        public ModuleRuntimeState State { get; private set; } = ModuleRuntimeState.NotStarted;
        public IReadOnlyList<string> DeclaredCapabilities { get; init; } = Array.Empty<string>();
        public ModuleApiBus? ApiBus { get; set; }
        public bool Started { get; private set; }
        public int DisposeCount { get; private set; }

        public event Action<string, System.Text.Json.JsonElement?>? EventReceived;
        public event Action<ModuleRuntimeFault>? Faulted;
#pragma warning disable CS0067 // 测试替身不触发命令声明（接口成员必须实现）
        public event Action<IReadOnlyList<ModuleCommandDecl>>? CommandsDeclared;
#pragma warning restore CS0067

        public Task StartAsync(int handshakeTimeoutMs = 5000)
        {
            Started = true;
            State = ModuleRuntimeState.Ready;
            return Task.CompletedTask;
        }

        public Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10_000)
            => Task.FromResult(new ModuleReply());

        public void RaiseFault(ModuleRuntimeFault fault) => Faulted?.Invoke(fault);
        public void RaiseEvent(string topic) => EventReceived?.Invoke(topic, null);
        public void Dispose() { DisposeCount++; State = ModuleRuntimeState.Exited; }
    }

    private static ModuleRuntimeSpec Spec(string id, ModuleTrustTier tier, IReadOnlyList<string>? seed = null)
        => new()
        {
            ModuleId = id,
            Tier = tier,
            SeedGrantFamilies = seed,
            Create = () => new FakeRuntime(id, tier),
        };

    [Fact]
    public void 按层配额_超限抛可恢复异常_释放后配额回来()
    {
        using var pool = new ModuleRuntimePool(maxTrusted: 2, maxUntrusted: 1);

        var u1 = pool.Acquire(Spec("u1", ModuleTrustTier.Untrusted));
        Assert.Equal(1, pool.UntrustedLiveCount);

        var ex = Assert.Throws<ModuleRuntimeQuotaException>(() => pool.Acquire(Spec("u2", ModuleTrustTier.Untrusted)));
        Assert.Equal(ModuleTrustTier.Untrusted, ex.Tier);
        Assert.Equal(1, ex.Limit);
        Assert.True(ModuleFault.From(ex).Recoverable);

        // 可信层的配额不受不可信层影响（按层分别记账）
        var t1 = pool.Acquire(Spec("t1", ModuleTrustTier.Trusted));
        Assert.Equal(1, pool.TrustedLiveCount);

        pool.Release(u1);
        Assert.Equal(0, pool.UntrustedLiveCount);
        var u3 = pool.Acquire(Spec("u3", ModuleTrustTier.Untrusted));   // 释放后配额回来
        Assert.Equal(1, pool.UntrustedLiveCount);
        Assert.NotNull(t1);
        Assert.NotNull(u3);
    }

    [Fact]
    public void 接线_总线与授权种子_由池一处做()
    {
        using var pool = new ModuleRuntimePool();
        var bus = new ModuleApiBus();
        pool.ApiBus = bus;

        // 种子用**空集**——官方随包模块可能声明空能力族：判据是"是否显式给出"，不是"空不空"。
        // 用空集还能断言池真的调了 EnsureSeeded（漏调的后果是运行时恒拒，fail-closed）。
        var rt = (FakeRuntime)pool.Acquire(Spec("fake-mod", ModuleTrustTier.Trusted, seed: Array.Empty<string>()));

        Assert.Same(bus, rt.ApiBus);
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted, ModuleAuthorizationStore.Get("fake-mod")!.Status);
    }

    [Fact]
    public void 接线_不给出种子_不写授权_运行时恒拒()
    {
        using var pool = new ModuleRuntimePool();
        pool.Acquire(Spec("third-party", ModuleTrustTier.Untrusted, seed: null));
        Assert.Null(ModuleAuthorizationStore.Get("third-party"));   // undecided = fail-closed
    }

    [Fact]
    public void 故障广播_带实例id与统一轴()
    {
        using var pool = new ModuleRuntimePool();
        string? seenId = null;
        ModuleRuntimeFault? seen = null;
        pool.FaultObserved += (id, f) => { seenId = id; seen = f; };

        var rt = (FakeRuntime)pool.Acquire(Spec("faulty", ModuleTrustTier.Untrusted));
        var fault = new ModuleRuntimeFault(ModuleFaultKind.Trapped, false, "崩了");
        rt.RaiseFault(fault);

        Assert.NotNull(seenId);
        Assert.StartsWith("faulty#", seenId);
        Assert.Same(fault, seen);
    }

    [Fact]
    public void 释放_幂等且只Dispose一次()
    {
        using var pool = new ModuleRuntimePool();
        var rt = (FakeRuntime)pool.Acquire(Spec("once", ModuleTrustTier.Trusted));
        pool.Release(rt);
        pool.Release(rt);                     // 重复释放不该炸
        Assert.Equal(1, rt.DisposeCount);
        Assert.Equal(0, pool.LiveCount);
    }

    [Fact]
    public void 强类型取回_类型不符立刻抛装配错误()
    {
        using var pool = new ModuleRuntimePool();
        var spec = Spec("typed", ModuleTrustTier.Trusted);
        Assert.Throws<InvalidCastException>(() => pool.Acquire<ModuleSidecarHost>(spec));
        Assert.Equal(0, pool.LiveCount);      // 取错类型不该留下一个占着配额的实例
    }

    [Fact]
    public void Dispose_回收全部在飞实例()
    {
        var pool = new ModuleRuntimePool();
        var a = (FakeRuntime)pool.Acquire(Spec("a", ModuleTrustTier.Trusted));
        var b = (FakeRuntime)pool.Acquire(Spec("b", ModuleTrustTier.Untrusted));
        pool.Dispose();
        Assert.Equal(1, a.DisposeCount);
        Assert.Equal(1, b.DisposeCount);
        Assert.Equal(0, pool.LiveCount);
    }
}
