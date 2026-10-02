using System;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// DSH 模块**宿主侧**端到端（contracts/dsh/v1 / ADR-0018 §5，issue #176）。
///
/// <para>与 <see cref="DshSidecarTests"/> 的分工：那一侧是线级协议（直接跟 sidecar 进程的
/// stdio 对话，钉方法/事件/错误码）；这一侧是**宿主集成** —— 真 <see cref="DshModuleService"/>
/// 拉真 DshSidecar.exe，走完整生命周期：懒激活 → 握手 → 首次 scan → 事件投影进
/// <see cref="DshSnapshot"/> → open → 撤退。CI 无 DSH，实况由 <c>DSH_SIDECAR_INJECT</c> 注入。</para>
///
/// <para>为什么值得单独一层：协议对不等于宿主对。握手常量、scan 三态在协议层绿了之后，
/// 仍可能出现"宿主没订阅事件""快照没被更新""撤退后快照被清空"这类只在集成层显形的缺陷。</para>
///
/// <remarks>与 <c>DshModuleServiceTests</c> 同挂 <c>PomodoroServiceSeam</c> 集合：两侧翻转的是
/// 同一批进程级全局接缝（ExePathProvider/ArgsProvider/DSH_SIDECAR_INJECT）。并行下会互相踩——
/// 实测表现是"真 exe 被换成假模块"从而报出本不该出现的 capability_not_declared。</remarks>
/// </summary>
[Collection("PomodoroServiceSeam")]
public class DshModuleHostTests
{
    private const string InjectVar = "DSH_SIDECAR_INJECT";

    /// <summary>
    /// 注入态拉起宿主服务。子进程在 spawn 那一刻继承环境，因此 EnsureStartedAsync 返回后
    /// 立即复位进程级变量——不把注入态泄漏给并行跑的其他用例。
    /// </summary>
    private static async Task<DshModuleService> StartAsync(string injectJson)
    {
        var previous = Environment.GetEnvironmentVariable(InjectVar);
        Environment.SetEnvironmentVariable(InjectVar, injectJson);
        var svc = new DshModuleService();
        try
        {
            await svc.EnsureStartedAsync(handshakeTimeoutMs: 20000);
        }
        finally
        {
            Environment.SetEnvironmentVariable(InjectVar, previous);
        }
        return svc;
    }

    /// <summary>快照是后台线程经事件帧更新的——poll-assert，不睡等固定时长。</summary>
    private static async Task WaitStateAsync(DshModuleService svc, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (svc.Snapshot.State == expected) return;
            await Task.Delay(50);
        }
        Assert.Fail($"等待快照状态 {expected} 超时（实际 {svc.Snapshot.State}，failure={svc.Snapshot.Failure}）");
    }

    /// <summary>等事件帧把 detail 投进快照（同上：poll-assert）。</summary>
    private static async Task WaitDetailAsync(DshModuleService svc, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            if (svc.Snapshot.Detail == expected) return;
            await Task.Delay(50);
        }
        Assert.Fail($"等待快照 detail {expected} 超时（实际 {svc.Snapshot.Detail ?? "<null>"}，failure={svc.Snapshot.Failure}）");
    }

    private static void GuardExeExists()
    {
        Assert.True(File.Exists(DshModuleService.ExePath),
            $"DSH 模块产物缺失（先构建解决方案）：{DshModuleService.ExePath}");
    }

    // ---------- 懒激活与首次 scan ----------

    [Fact]
    public async Task 懒激活_首次scan落点后_快照Ready且无降级原因()
    {
        GuardExeExists();
        using var svc = await StartAsync("""{"state":"running","detail":"注入-running"}""");

        await WaitStateAsync(svc, "running");
        Assert.True(svc.Snapshot.Ready, $"首次 scan 后应 Ready（failure={svc.Snapshot.Failure}）");
        Assert.Null(svc.Snapshot.Failure);
    }

    [Theory]
    [InlineData("not_installed")]
    [InlineData("stopped")]
    [InlineData("running")]
    public async Task 三态注入_逐个投影进快照(string state)
    {
        GuardExeExists();
        using var svc = await StartAsync("{\"state\":\"" + state + "\",\"detail\":\"注入-" + state + "\"}");

        // 等 detail 而不是等 state：快照的 state 初值就是 "not_installed"，
        // 注入同值时"等 state"会立刻命中——那是默认值不是事件投影，会把没收到事件也判成绿
        await WaitDetailAsync(svc, "注入-" + state);
        Assert.Equal(state, svc.Snapshot.State);
        Assert.True(svc.Snapshot.Ready);
    }

    // ---------- open 动作 ----------

    [Fact]
    public async Task open_落点后_状态事件回推快照()
    {
        GuardExeExists();
        using var svc = await StartAsync("""{"state":"stopped","detail":"注入-首扫"}""");
        await WaitStateAsync(svc, "stopped");

        // 注入态 open 不真启动 DSH（契约 §测试注入），但必须照样回一帧 state
        await svc.OpenAsync();

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline && svc.Snapshot.Detail == "注入-首扫")
            await Task.Delay(50);
        Assert.True(svc.Snapshot.Ready, "open 后边车应仍在服务（注入态不触发真实激活）");
        Assert.Equal("stopped", svc.Snapshot.State);
    }

    // ---------- 撤退与降级 ----------

    [Fact]
    public async Task 面板不可见_撤退后_保留快照但不再Ready()
    {
        GuardExeExists();
        using var svc = await StartAsync("""{"state":"running","detail":"注入-running"}""");
        await WaitStateAsync(svc, "running");

        svc.OnPanelVisibility(false);

        Assert.False(svc.Snapshot.Ready);
        Assert.Equal("running", svc.Snapshot.State);   // 快照保留：撤退不等于状态归零
        Assert.Null(svc.Snapshot.Failure);             // 主动撤退不是故障
    }

    [Fact]
    public async Task 模块产物缺失_抛SpawnFailed并落降级原因()
    {
        var original = DshModuleService.ExePathProvider;
        DshModuleService.ExePathProvider = () => Path.Combine(Path.GetTempPath(), "no-such-dsh-sidecar.exe");
        using var svc = new DshModuleService();
        try
        {
            var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
                () => svc.EnsureStartedAsync(handshakeTimeoutMs: 5000));

            Assert.Equal(SidecarFailureKind.SidecarSpawnFailed, ex.Kind);
            Assert.False(svc.Snapshot.Ready);
            Assert.NotNull(svc.Snapshot.Failure);
            Assert.Contains("模块产物缺失", svc.Snapshot.Failure!, StringComparison.Ordinal);
        }
        finally
        {
            DshModuleService.ExePathProvider = original;
        }
    }
}
