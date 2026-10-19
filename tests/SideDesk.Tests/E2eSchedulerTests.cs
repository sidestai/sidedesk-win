using System;
using System.IO;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// E2eScheduler 调度核心单测（#707 多会话互踩治理）：
/// Service 档放行 / Desktop 档互斥 / 排队 / 陈旧锁回收 / 释放后重入。
/// 锁目录经 SIDESK_E2E_LOCK_DIR 隔离到本用例专属临时目录，不碰真实调度面。
/// </summary>
public class E2eSchedulerTests : IDisposable
{
    private readonly TempEnv _env;
    private readonly string _prevLockDir;

    public E2eSchedulerTests()
    {
        _env = TempEnv.Create();
        _prevLockDir = Environment.GetEnvironmentVariable("SIDESK_E2E_LOCK_DIR") ?? "";
        Environment.SetEnvironmentVariable("SIDESK_E2E_LOCK_DIR", _env.RootPath);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SIDESK_E2E_LOCK_DIR",
            string.IsNullOrEmpty(_prevLockDir) ? null : _prevLockDir);
        _env.Dispose();
    }

    [Fact]
    public async Task Service档_立即放行_空租约不持锁()
    {
        using var lease = await E2eScheduler.AcquireAsync(E2eResourceKind.Service, timeoutMs: 1000);
        Assert.False(lease.IsHeld);
        Assert.False(File.Exists(E2eScheduler.DesktopLockPath)); // 不产生任何锁文件
    }

    [Fact]
    public async Task Desktop档_取得锁_租约持有中()
    {
        using var lease = await E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 1000);
        Assert.True(lease.IsHeld);
        Assert.True(File.Exists(E2eScheduler.DesktopLockPath));
    }

    [Fact]
    public async Task Desktop档_互斥_活锁不被抢占_第二租约超时()
    {
        using var held = await E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 1000);

        // 锁内容指向**本测试进程**（活着）→ 第二个租约不得回收抢占，只能等到超时
        var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 600));
        Assert.Contains("Desktop", ex.Message);
    }

    [Fact]
    public async Task Desktop档_排队_先到者释放后_后到者取得()
    {
        var first = await E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 1000);
        first.Dispose();

        using var second = await E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 1000);
        Assert.True(second.IsHeld);
    }

    [Fact]
    public async Task Desktop档_陈旧锁回收_持有者进程已死_被认领()
    {
        // 手工造一个「死人锁」：PID 取几乎不可能存在的值（Windows PID 上限 0x400000）
        var stalePid = 4_194_303;
        try { using var _ = System.Diagnostics.Process.GetProcessById(stalePid); }
        catch (ArgumentException) { /* 预期不存在 */ }
        catch { /* 万一存在：换一个再验（下面的断言同样成立的前提是它不存活） */ }

        Directory.CreateDirectory(E2eScheduler.LockDir);
        File.WriteAllText(E2eScheduler.DesktopLockPath,
            $"{{\"Pid\":{stalePid},\"AcquiredUtc\":\"2026-10-01T00:00:00Z\"}}");

        // StaleAfterMs 调小让等待方尽快做陈旧检查（默认 10s 太久）
        var prev = E2eScheduler.StaleAfterMs;
        E2eScheduler.StaleAfterMs = 200;
        try
        {
            using var lease = await E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 5000);
            Assert.True(lease.IsHeld); // 死锁被回收后取得
        }
        finally { E2eScheduler.StaleAfterMs = prev; }
    }

    [Fact]
    public async Task Desktop档_释放后可重入()
    {
        for (var i = 0; i < 3; i++)
        {
            using var lease = await E2eScheduler.AcquireAsync(E2eResourceKind.Desktop, timeoutMs: 1000);
            Assert.True(lease.IsHeld);
        }
        Assert.False(File.Exists(E2eScheduler.DesktopLockPath)); // 每轮释放都删干净
    }
}
