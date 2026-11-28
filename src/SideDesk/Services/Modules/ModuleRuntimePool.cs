using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块运行时池（ADR-0027）——**宿主侧唯一持有"现在有几个模块运行时活着"的地方**。
///
/// <para><b>它补的是什么</b>：两个宿主各自能建实例（<see cref="ModuleSidecarHost"/> /
/// <see cref="WasmModuleHost"/>），但没有任何一处知道**全局有多少个在飞**。于是
/// "N 张卡片 = N 个常驻进程"没有上限，沙箱的"引擎 + 线性内存"也没有总额控制 —— 资源
/// 边界只存在于单个实例内部。池把这件事收到一处：**配额（防超建）+ 记账（可观测）+ 统一释放**。</para>
///
/// <para><b>与 DSec 的对应</b>：DSec 用"共享回收 + 资源超配 + 按层配额"把工厂化的沙箱压在一个
/// 可观测的资源面里；本池是它在单机桌面尺度的对应物 —— 没有跨机器调度，但同样
/// **按信任层分别是多少配额、当前在飞多少、谁被拒了**（<see cref="FaultObserved"/> + 审计日志）。</para>
///
/// <para><b>不做实例复用</b>：终结后的实例状态不可信（沙箱见 ADR-0026 §6；Sidecar 进程死了也一样），
/// 所以池只做"建 → 用 → 释放"，不做"借出 → 归还 → 再借出"。这与 DSec 的"回收"同位：
/// 回收的是**资源**，不是把用脏的沙箱洗干净再用。</para>
///
/// <para><b>进程级默认实例</b><see cref="Default"/>：与 <see cref="ModuleApiBus.Default"/> 同形
/// （两者都是"进程级独占资源"的天然单点）。测试用 <see cref="Override"/> 换成隔离实例
/// —— ADR-0003 的属性接缝模式。</para>
/// </summary>
public sealed class ModuleRuntimePool : IDisposable
{
    /// <summary>可信层的默认配额。Sidecar 是完整进程，数量按"卡片数"量级给宽 —— 32 够任何合理面板。</summary>
    public const int DefaultMaxTrusted = 32;

    /// <summary>
    /// 不可信层的默认配额。沙箱是进程内引擎（每个实例一份 Engine + 线性内存），
    /// 且它是"用户装了第三方模块"才出现的路径 —— 4 是"够用但不放任"的保守值。
    /// </summary>
    public const int DefaultMaxUntrusted = 4;

    /// <summary>进程级默认池。</summary>
    public static ModuleRuntimePool Default { get; } = new();

    /// <summary>测试缝隙（ADR-0003 属性形态）：非 null 时 <see cref="Active"/> 指向它。</summary>
    internal static ModuleRuntimePool? Override;

    /// <summary>当前生效的池（<see cref="Override"/> ?? <see cref="Default"/>）。</summary>
    public static ModuleRuntimePool Active => Override ?? Default;

    /// <summary>
    /// 消费方取池的**唯一入口**：优先组合根（ADR-0025 §3 登记只发生在装配处），未登记则回落
    /// 进程级默认（测试宿主不装配容器，仍要能跑）。两条路指回同一个进程级事实 —— 池不是"可换的实现"，
    /// 是独占资源（与 <see cref="ModuleApiBus.Default"/> 同性质）。
    /// </summary>
    public static ModuleRuntimePool Current
        => Composition.AppContainer.TryResolve<ModuleRuntimePool>(out var resolved) && resolved is not null
            ? resolved
            : Active;

    private readonly int _maxTrusted;
    private readonly int _maxUntrusted;
    private readonly ConcurrentDictionary<string, Entry> _live = new(StringComparer.Ordinal);

    private int _trustedLive;
    private int _untrustedLive;
    private int _seq;
    private volatile bool _disposed;

    /// <summary>
    /// 能力总线（与两层共享）。默认 <see cref="ModuleApiBus.Default"/>；测试可换成隔离实例。
    /// <c>Acquire</c> 会给每个运行时挂上它 —— 挂载点唯一，杜绝"某个模块忘了接总线"。
    /// </summary>
    public ModuleApiBus ApiBus { get; set; } = ModuleApiBus.Default;

    /// <summary>
    /// 命令路由器（ADR-0031 P2）：非 null 时 <c>Acquire</c>/<c>Release</c> 自动接线/摘除
    /// 模块命令（commands.declare → CommandBus）。null = 未装配容器（测试宿主），跳过。
    /// </summary>
    public ModuleCommandRouter? CommandRouter { get; set; }

    /// <summary>
    /// 池上观察到的边界失败（实例 id + 统一轴投影）。**后台线程触发**（可能来自任意运行时的调用线程）。
    /// 与运行时自身的 <see cref="IModuleRuntime.Faulted"/> 是同一事实的两种范围：那个给"关心我自己"的，
    /// 这个给"关心全部"的（降级态看板、诊断面板、CI 夹具）。
    /// </summary>
    public event Action<string, ModuleRuntimeFault>? FaultObserved;

    /// <summary>在飞实例数（已 Acquire 未 Release）。</summary>
    public int LiveCount => _live.Count;

    /// <summary>可信层在飞实例数。</summary>
    public int TrustedLiveCount => Volatile.Read(ref _trustedLive);

    /// <summary>不可信层在飞实例数。</summary>
    public int UntrustedLiveCount => Volatile.Read(ref _untrustedLive);

    /// <summary>在飞实例的快照（诊断用；按实例 id 排序）。</summary>
    public IReadOnlyList<PooledModuleRuntime> Live
        => _live.Values.Select(e => e.Describe()).OrderBy(d => d.InstanceId, StringComparer.Ordinal).ToList();

    /// <summary>池化实例的一行描述（<see cref="Live"/> 的元素）。</summary>
    public sealed record PooledModuleRuntime(string InstanceId, string ModuleId, ModuleTrustTier Tier, ModuleRuntimeState State);

    public ModuleRuntimePool(int maxTrusted = DefaultMaxTrusted, int maxUntrusted = DefaultMaxUntrusted)
    {
        if (maxTrusted < 1) throw new ArgumentOutOfRangeException(nameof(maxTrusted), "可信层配额至少 1");
        if (maxUntrusted < 1) throw new ArgumentOutOfRangeException(nameof(maxUntrusted), "不可信层配额至少 1");
        _maxTrusted = maxTrusted;
        _maxUntrusted = maxUntrusted;
    }

    /// <summary>
    /// 按声明建一个运行时并纳入记账。**不启动** —— 启动由调用方调
    /// <see cref="IModuleRuntime.StartAsync"/>（各自有超时口径），失败时调用方必须
    /// <see cref="Release"/> 归还配额（否则池会记着一个永远起不来的实例）。
    ///
    /// <para>拒绝形态：该层在飞数达上限 → <see cref="ModuleRuntimeQuotaException"/>（可恢复）。
    /// 与边界失败同族：绝不退化成"返回 null 让调用方自己判断"（ADR-0018 §6 硬规则 3）。</para>
    /// </summary>
    public IModuleRuntime Acquire(ModuleRuntimeSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 配额：先占位再检查 —— 反过来的话，并发 Acquire 会一起看到"还差一个"而同时通过。
        // 超限时必须把占位退回去，否则一次拒绝会永久吃掉一个名额。
        ref int counter = ref (spec.Tier == ModuleTrustTier.Untrusted ? ref _untrustedLive : ref _trustedLive);
        var limit = spec.Tier == ModuleTrustTier.Untrusted ? _maxUntrusted : _maxTrusted;
        var now = Interlocked.Increment(ref counter);
        if (now > limit)
        {
            Interlocked.Decrement(ref counter);
            throw new ModuleRuntimeQuotaException(spec.Tier, limit, now - 1);
        }

        IModuleRuntime runtime;
        try
        {
            runtime = spec.Create()
                ?? throw new InvalidOperationException(
                    $"ModuleRuntimeSpec.Create 返回 null（模块 {spec.ModuleId}）——工厂必须给出运行时实例");
        }
        catch
        {
            Interlocked.Decrement(ref counter);
            throw;
        }

        var instanceId = $"{spec.ModuleId}#{Interlocked.Increment(ref _seq)}";
        try
        {
            Wire(spec, runtime, instanceId);
        }
        catch
        {
            Interlocked.Decrement(ref counter);
            try { runtime.Dispose(); } catch { /* 构造失败的清理不掩盖原异常 */ }
            throw;
        }

        _live[instanceId] = new Entry(instanceId, spec, runtime);
        CommandRouter?.Wire(runtime);
        SideDesk.Framework.RuntimeLog.Debug("Modules",
            $"[pool] +{instanceId}（层={spec.Tier}，在飞 可信 {_trustedLive}/不可信 {_untrustedLive}）");
        return runtime;
    }

    /// <summary>
    /// 取回**强类型**运行时（池内部一律按 <see cref="IModuleRuntime"/> 记账）。给"明确知道自己用的是
    /// 哪个后端"的调用方用（例如模块服务要读 <see cref="ModuleSidecarHost.StderrTailLines"/>）。
    /// 工厂造出来的类型不对时**先归还再抛** —— 类型不符是装配错误，不该顺手留下一个占着配额的孤儿
    /// （记账与归还同在一处做，才不会有"抛了异常但计数器没退"的缝）。
    /// </summary>
    public T Acquire<T>(ModuleRuntimeSpec spec) where T : class, IModuleRuntime
    {
        var runtime = Acquire(spec);
        if (runtime is T typed) return typed;
        Release(runtime);
        throw new InvalidCastException(
            $"ModuleRuntimeSpec 造出来的是 {runtime.GetType().Name}，不是 {typeof(T).Name}（模块 {spec.ModuleId}）");
    }

    /// <summary>
    /// 归还配额并释放运行时。**幂等**：未知 / 已释放的实例静默返回（重复 Release 不该炸
    /// —— 它常发生在"失败路径清理"与"正常 Dispose"重叠时）。
    /// </summary>
    public void Release(IModuleRuntime? runtime)
    {
        if (runtime is null) return;
        var hit = _live.FirstOrDefault(kv => ReferenceEquals(kv.Value.Runtime, runtime));
        if (hit.Value is null) return;   // 非本池管理 / 已释放
        if (!_live.TryRemove(hit.Key, out var entry)) return;   // 并发 Release 只让一个生效

        ref int counter = ref (entry.Spec.Tier == ModuleTrustTier.Untrusted ? ref _untrustedLive : ref _trustedLive);
        Interlocked.Decrement(ref counter);
        CommandRouter?.Unwire(runtime);   // 命令摘除先于 Dispose：在飞调用尽早拿 4104 终态
        try { runtime.Dispose(); } catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Warn("Modules", $"[pool] -{hit.Key} 释放异常：{ex.GetType().Name}: {ex.Message}");
        }
        SideDesk.Framework.RuntimeLog.Debug("Modules",
            $"[pool] -{hit.Key}（层={entry.Spec.Tier}，在飞 可信 {_trustedLive}/不可信 {_untrustedLive}）");
    }

    /// <summary>给运行时接线：授权种子、能力总线、握手期能力校验、失败投影订阅 —— **全部收在一处**。</summary>
    private void Wire(ModuleRuntimeSpec spec, IModuleRuntime runtime, string instanceId)
    {
        // 授权种子（ADR-0019 §2 安装时刻，v1 信任口径）：判据是 **null 与否**，不是空不空 ——
        // 官方随包模块即便声明的能力族是空集也要种授权，用 Count>0 会把空声明漏掉。显式给出 = 官方随包模块，种成已授权。
        if (spec.SeedGrantFamilies is { } families)
            ModuleAuthorizationStore.EnsureSeeded(spec.ModuleId, families);

        runtime.ApiBus = ApiBus;

        // 握手期能力子集校验（ADR-0019 §2 握手时刻）：只有 Sidecar 后端有"握手"这一时刻 ——
        // 沙箱的声明在构造时定死（ABI 里没有 initialize 的能力声明字段），其判据仍是 Bus 的调用时刻。
        if (spec.ValidateCapabilities && runtime is ModuleSidecarHost sidecar)
            sidecar.CapabilityValidator = BuildHandshakeValidator(spec.ModuleId, sidecar);

        runtime.Faulted += fault =>
        {
            SideDesk.Framework.RuntimeLog.Info("Modules", $"[pool] 故障 {instanceId} —— {fault.Describe()}");
            try { FaultObserved?.Invoke(instanceId, fault); }
            catch (Exception ex) { SideDesk.Framework.RuntimeLog.Warn("Modules", $"[pool] 故障观察者异常（忽略）：{ex.Message}"); }
        };
    }

    /// <summary>
    /// 握手期能力校验器（原样收拢自两个模块服务里逐字重复的那段 lambda，ADR-0019 §5「同判据两实现」）。
    /// 违约即 <see cref="SidecarFailureKind.HandshakeRejected"/>（确定性，不重试），并把 stderr 尾
    /// 一并取证 —— 与迁移前逐字一致。
    /// </summary>
    private static Action<IReadOnlyList<string>, IReadOnlyList<string>, IReadOnlyList<string>>
        BuildHandshakeValidator(string moduleId, ModuleSidecarHost host)
        => (declared, provided, supersedes) =>
        {
            var errors = CapabilityRegistry.Validate(moduleId, declared, provided, supersedes,
                // 接管是否生效看用户确认记录（ADR-0019 §3）：注册表保持无状态，确认查询在此注入
                (id, capability) => ModuleAuthorizationStore.GetSupersedeConsent(id, capability) != null);
            if (errors.Count > 0)
                throw new ModuleSidecarException(SidecarFailureKind.HandshakeRejected,
                    string.Join("; ", errors), recoverable: false,
                    string.Join("\n", host.StderrTailLines()));
        };

    /// <summary>释放池与全部在飞运行时（进程退出 / 测试隔离）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var kv in _live.ToArray())
        {
            if (_live.TryRemove(kv.Key, out var entry))
            {
                CommandRouter?.Unwire(entry.Runtime);
                try { entry.Runtime.Dispose(); } catch { /* 收尾不抛 */ }
            }
        }
        Interlocked.Exchange(ref _trustedLive, 0);
        Interlocked.Exchange(ref _untrustedLive, 0);
    }

    private sealed record Entry(string InstanceId, ModuleRuntimeSpec Spec, IModuleRuntime Runtime)
    {
        public PooledModuleRuntime Describe() => new(InstanceId, Spec.ModuleId, Spec.Tier, Runtime.State);
    }
}
