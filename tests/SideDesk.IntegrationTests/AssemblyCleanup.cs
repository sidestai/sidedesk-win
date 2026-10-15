using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 测试装配的**启动清扫**（E2E 测试飞轮的收尾环，#54 的机制补环；#707 起改为归属化）：
/// 装配加载即回收「归属会话已死亡」的 SideDesk/--test-mode 残留与其会话目录。
///
/// <para><b>为什么有它</b>：ProcessReaper 的 kill-on-close 作业兜"宿主死亡"场景，
/// cleanup-test-processes.ps1 兜"构建后手工清扫"——但两者的缝隙是：**失败测试的残留
/// 会一直活到下一个 ProcessHost.StartAsync 才被顺带清**，CI 集成 job 崩在中途时残留
/// 跨 run 污染自托管 runner 的工作区。装配启动时先扫一遍，把这个缝隙从机制上关掉。</para>
///
/// <para><b>安全边界（#707 多会话互踩治理后的口径变化）</b>：只回收 <c>session.json</c> 标记
/// 「owner（测试进程）已死」的会话——**不再**按 exe 路径扫杀本仓库全部 SideDesk 实例。
/// 老口径会把**别的 AI 会话正在跑**的被测进程当残留杀掉，正是多会话互踩的根源之一。
/// 无主（连 session.json 都没写成就崩的）进程留给 ProcessReaper 作业与
/// tools/tests/cleanup-test-processes.ps1 兜底，这里宁可漏杀也不误杀活会话。</para>
/// </summary>
internal static class AssemblyCleanup
{
    [ModuleInitializer]
    internal static void Initialize() => SweepStaleAppInstances();

    /// <summary>回收「归属会话已死」的残留实例与陈旧会话目录。返回回收数（测试可见，方便断言日志）。</summary>
    internal static int SweepStaleAppInstances()
    {
        var killed = 0;
        try
        {
            var sessionsRoot = SideDesk.TestKit.E2eScheduler.SessionsDir;
            if (!Directory.Exists(sessionsRoot)) return 0;

            foreach (var dir in Directory.GetDirectories(sessionsRoot))
            {
                try
                {
                    var metaPath = Path.Combine(dir, "session.json");
                    if (File.Exists(metaPath))
                    {
                        var meta = JsonSerializer.Deserialize<SessionMeta>(File.ReadAllText(metaPath));
                        if (meta is { OwnerPid: > 0 } && IsProcessAlive(meta.OwnerPid))
                            continue; // 活跃会话——绝不碰（#707 的核心边界）

                        if (meta is { AppPid: > 0 } && IsProcessAlive(meta.AppPid))
                        {
                            try
                            {
                                Process.GetProcessById(meta.AppPid).Kill(entireProcessTree: true);
                                killed++;
                            }
                            catch { /* 已退出/权限不足——继续清目录 */ }
                        }
                        Directory.Delete(dir, true);
                    }
                    else if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddHours(-1))
                    {
                        // 连 session.json 都没写成就崩的无主会话目录：1h 后按陈旧回收（进程兜底在别处，见类注释）
                        Directory.Delete(dir, true);
                    }
                }
                catch { /* 单个目录失败不影响其余 */ }
            }

            // 陈旧目录兜底（TempEnv.PurgeStaleRoots 同款判据）：被占用删失败穿越回收窗口的最后兜底
            foreach (var dir in Directory.GetDirectories(sessionsRoot))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddHours(-24))
                        Directory.Delete(dir, true);
                }
                catch { /* 同上 */ }
            }
        }
        catch { /* 清扫兜底失败不阻塞测试装配 */ }
        return killed;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch { return true; } // 权限/平台差异：保守按存活，不误杀活会话
    }

    private sealed class SessionMeta
    {
        public int OwnerPid { get; set; }
        public int AppPid { get; set; }
        public DateTime StartedUtc { get; set; }
    }
}
