using System;
using System.IO;
using SideDesk.Models;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>边车重启退避策略（ADR-0018 §5 Backoff/CircuitOpen）——纯逻辑与熔断行为。</summary>
public class SidecarBackoffPolicyTests
{
    [Fact]
    public void 指数退避_封顶max()
    {
        var p = new SidecarBackoffPolicy(baseMs: 1000, maxMs: 30000, tripThreshold: 5);
        Assert.Equal(1000, p.NextDelayMs(1));
        Assert.Equal(2000, p.NextDelayMs(2));
        Assert.Equal(4000, p.NextDelayMs(3));
        Assert.Equal(8000, p.NextDelayMs(4));
        Assert.Equal(16000, p.NextDelayMs(5));
        Assert.Equal(30000, p.NextDelayMs(6));    // 封顶
        Assert.Equal(30000, p.NextDelayMs(100));  // 大 attempt 溢出安全
    }

    [Fact]
    public void 阈值判定_达到即熔断()
    {
        var p = new SidecarBackoffPolicy(tripThreshold: 5);
        Assert.False(p.ShouldTrip(4));
        Assert.True(p.ShouldTrip(5));
        Assert.True(p.ShouldTrip(6));
    }

    [Fact]
    public void 非法参数_构造即抛()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SidecarBackoffPolicy(baseMs: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SidecarBackoffPolicy(baseMs: 5000, maxMs: 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SidecarBackoffPolicy(tripThreshold: 0));
    }
}

/// <summary>
/// 熔断行为（ADR-0018 §5 CircuitOpen）：连续失败达阈值 → 停止自动重试、降级态点名；
/// 手动 RestartAsync 复位熔断（用户意图 = 全新一轮）。进程产物经接缝注入为不存在路径，
/// spawn 失败即时返回（无真实进程等待）。
/// </summary>
public class PomodoroModuleServiceCircuitTests : IDisposable
{
    private static readonly string BadPath = Path.Combine(
        Path.GetTempPath(), "no-such-dir-pomodoro-test", "PomodoroSidecar.exe");

    public PomodoroModuleServiceCircuitTests()
        => PomodoroModuleService.ExePathProvider = () => BadPath;

    public void Dispose() => PomodoroModuleService.ExePathProvider = () => PomodoroModuleService.ExePath;

    [Fact]
    public async Task 连续失败达阈值_熔断并点名手动重试()
    {
        var svc = new PomodoroModuleService(new PomodoroSettings());
        try
        {
            ModuleSidecarException? last = null;
            for (var i = 1; i <= 5; i++)
            {
                last = await Assert.ThrowsAsync<ModuleSidecarException>(() => svc.EnsureStartedAsync());
            }
            Assert.NotNull(last);
            Assert.Equal(SidecarFailureKind.SidecarSpawnFailed, last!.Kind);
            Assert.Contains("熔断", svc.Snapshot.Failure);
            // 熔断后继续调用仍失败（产物确实不存在），但语义保持熔断
            _ = await Assert.ThrowsAsync<ModuleSidecarException>(() => svc.EnsureStartedAsync());
            Assert.Contains("熔断", svc.Snapshot.Failure);
        }
        finally { svc.Dispose(); }
    }

    [Fact]
    public async Task 手动RestartAsync_复位熔断给全新一轮()
    {
        var svc = new PomodoroModuleService(new PomodoroSettings());
        try
        {
            for (var i = 0; i < 5; i++)
                await Assert.ThrowsAsync<ModuleSidecarException>(() => svc.EnsureStartedAsync());
            Assert.Contains("熔断", svc.Snapshot.Failure);

            // 手动重试：熔断复位；产物仍不存在 → 本轮失败（普通降级态，非熔断）
            await Assert.ThrowsAsync<ModuleSidecarException>(() => svc.RestartAsync());
            Assert.DoesNotContain("熔断", svc.Snapshot.Failure);
        }
        finally { svc.Dispose(); }
    }
}
