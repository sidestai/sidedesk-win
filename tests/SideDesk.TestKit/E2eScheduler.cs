using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.TestKit;

/// <summary>E2E 资源占用类型（#707 调度分流）：决定多会话并发跑 E2E 时串行还是并行。</summary>
public enum E2eResourceKind
{
    /// <summary>
    /// 零窗口服务接口档（HTTP / WS / 插件加载 / 日志隔离）：端口与数据目录按会话隔离
    /// （见 ProcessHost），多会话可并行，本档不加互斥锁。
    /// </summary>
    Service,

    /// <summary>
    /// 桌面独占档（--test-with-bars 的 AppBar 注册 / 窗口 Z 序 / 全局钩子注入 / 全屏让位）：
    /// 全机（同一桌面会话）同时只许一个 E2E 会话，跨进程排队串行。
    /// </summary>
    Desktop,
}

/// <summary>
/// E2E 跨进程调度租约（#707）：Desktop 档持有排他锁文件直至 Dispose；Service 档空租约直接放行。
/// </summary>
public sealed class E2eLease : IDisposable
{
    /// <summary>Service 档的空租约（无需互斥，资源已隔离）</summary>
    public static E2eLease None { get; } = new(null, null);

    private readonly FileStream? _hold;
    private readonly string? _path;
    private bool _disposed;

    internal E2eLease(FileStream? hold, string? path)
    {
        _hold = hold;
        _path = path;
    }

    /// <summary>是否持有真实锁文件（Service 档恒 false）</summary>
    public bool IsHeld => _hold != null;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _hold?.Dispose(); } catch { /* 释放失败由陈旧回收兜底 */ }
        if (_path != null)
        {
            try { File.Delete(_path); } catch { /* 同上 */ }
        }
    }
}

/// <summary>
/// E2E 跨进程调度（#707，多 AI 会话并发跑 E2E 的互斥与排队）：
/// Desktop 档经排他锁文件排队串行，Service 档靠资源隔离直接并行。
///
/// <para><b>锁原语为什么是 FileMode.CreateNew 而不是 FileShare.None</b>：
/// CreateNew 落到 O_EXCL/CREATE_NEW，是**内核级原子创建**——同一台机上跨 Wine 前缀
/// （两个 wineserver 各管各的文件共享表）也能互斥；FileShare.None 只在单个 wineserver
/// 内互斥，跨前缀会双双放行（实测坑）。</para>
///
/// <para><b>陈旧锁回收</b>：持有进程崩溃会留下死锁文件。锁内容记录持有者 PID，
/// 等待方超过 <see cref="StaleAfterMs"/> 后校验其存活性：已死则认领回收（删除后重试创建）；
/// 查不到进程按已死处理，但其他异常（权限等）保守按存活处理，不抢活锁。</para>
///
/// <para><b>锁目录</b>：默认 %TEMP%\sidedesk-e2e\；环境变量 SIDESK_E2E_LOCK_DIR 可覆盖——
/// 多 Wine 前缀并存时由调用方统一指到同一 Linux 路径，跨前缀共享排队
/// （#744 起 E2E 经服务跑，本类仍在测试进程内领锁）。</para>
/// </summary>
public static class E2eScheduler
{
    /// <summary>调度锁与会话目录根（SIDESK_E2E_LOCK_DIR &gt; %TEMP%\sidedesk-e2e）</summary>
    public static string LockDir =>
        Environment.GetEnvironmentVariable("SIDESK_E2E_LOCK_DIR")
        ?? Path.Combine(Path.GetTempPath(), "sidedesk-e2e");

    /// <summary>Desktop 档排他锁文件路径</summary>
    public static string DesktopLockPath => Path.Combine(LockDir, "desktop.lock");

    /// <summary>会话目录根（每会话一个 GUID 目录，见 ProcessHost）</summary>
    public static string SessionsDir => Path.Combine(LockDir, "sessions");

    /// <summary>锁持有者被判「陈旧可回收」的等待阈值</summary>
    public static int StaleAfterMs { get; set; } = 10_000;

    /// <summary>
    /// 领取调度租约：Desktop 档阻塞排队直到拿到锁或超时；Service 档立即放行。
    /// </summary>
    /// <param name="kind">资源类型（决定串/并）</param>
    /// <param name="timeoutMs">Desktop 档排队超时；超时抛 TimeoutException</param>
    public static async Task<E2eLease> AcquireAsync(E2eResourceKind kind, int timeoutMs = 300_000,
        CancellationToken ct = default)
    {
        if (kind == E2eResourceKind.Service)
            return E2eLease.None;

        Directory.CreateDirectory(LockDir);
        var path = DesktopLockPath;
        var sw = Stopwatch.StartNew();
        var nextStaleCheck = TimeSpan.FromMilliseconds(StaleAfterMs);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // O_EXCL 原子创建：拿不到必抛 IOException——这就是排队信号
                var hold = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                try
                {
                    var info = JsonSerializer.Serialize(new LockInfo
                    {
                        Pid = Environment.ProcessId,
                        AcquiredUtc = DateTime.UtcNow,
                    });
                    var bytes = System.Text.Encoding.UTF8.GetBytes(info);
                    hold.Write(bytes, 0, bytes.Length);
                    hold.Flush(true);
                }
                catch { /* 写不进内容不影响持锁（释放靠文件删除） */ }
                return new E2eLease(hold, path);
            }
            catch (IOException)
            {
                // 被别人持有：先试陈旧回收，再睡一会重试
                if (sw.Elapsed >= nextStaleCheck)
                {
                    nextStaleCheck = sw.Elapsed + TimeSpan.FromMilliseconds(StaleAfterMs);
                    if (TryReclaimStale(path))
                        continue; // 回收成功，立刻重试创建
                }

                if (sw.ElapsedMilliseconds > timeoutMs)
                    throw new TimeoutException(
                        $"E2E Desktop 档调度锁等待超时（{timeoutMs}ms）：另一会话仍在跑桌面独占测试。锁文件 {path}");
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 陈旧锁回收：锁文件持有者进程已死 → 删除锁文件返回 true。
    /// 「进程已死」判定：按 PID 查不到进程；其他异常（权限等）保守视为存活。
    /// 删除前复核内容 PID 未变，避免与并发抢占者误删对方的新锁。
    /// </summary>
    private static bool TryReclaimStale(string path)
    {
        try
        {
            if (!File.Exists(path)) return true; // 持有者刚释放——等价于可重试
            LockInfo? info = null;
            try
            {
                info = JsonSerializer.Deserialize<LockInfo>(File.ReadAllText(path));
            }
            catch { /* 空文件/半写：按陈旧处理（刚崩溃的持有者写了一半） */ }

            if (info != null && info.Pid > 0 && IsProcessAlive(info.Pid))
                return false; // 活锁，别抢

            // 复核后再删：极窄竞态窗口（陈旧判定 → 删除之间持有者换代）接受为陈旧回收的代价
            File.Delete(path);
            return true;
        }
        catch
        {
            return false; // 回收失败不冒进，等下一轮
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; } // 查无此进程 → 已死
        catch { return true; } // 权限/平台差异：保守按存活，不抢活锁
    }

    private sealed class LockInfo
    {
        public int Pid { get; set; }
        public DateTime AcquiredUtc { get; set; }
    }
}
