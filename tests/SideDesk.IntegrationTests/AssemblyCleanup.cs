using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 测试装配的**启动清扫**（E2E 测试飞轮的收尾环，#54 的机制补环）：
/// 装配加载即回收上一轮崩剩的、本仓库 bin 下的 SideDesk/--test-mode 实例。
///
/// <para><b>为什么有它</b>：ProcessReaper 的 kill-on-close 作业兜"宿主死亡"场景，
/// cleanup-test-processes.ps1 兜"构建后手工清扫"——但两者的缝隙是：**失败测试的残留
/// 会一直活到下一个 ProcessHost.StartAsync 才被顺带清**，CI 集成 job 崩在中途时残留
/// 跨 run 污染自托管 runner 的工作区。装配启动时先扫一遍，把这个缝隙从机制上关掉。</para>
///
/// <para><b>安全边界</b>：只杀可执行文件位于本仓库目录内的实例（与 cleanup 脚本同判据）——
/// 用户安装在生产路径的真实实例不受影响。</para>
/// </summary>
internal static class AssemblyCleanup
{
    [ModuleInitializer]
    internal static void Initialize() => SweepStaleAppInstances();

    /// <summary>回收本仓库 bin 下的 SideDesk 残留实例。返回回收数（测试可见，方便断言日志）。</summary>
    internal static int SweepStaleAppInstances()
    {
        string? root;
        try { root = SideDesk.TestKit.ProcessHost.FindRepoRoot(); }
        catch { return 0; }   // 定位不到仓库根（异常宿主）——不清扫也不炸装配

        var killed = 0;
        foreach (var p in Process.GetProcessesByName("SideDesk"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path != null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    killed++;
                }
            }
            catch { /* 已退出/权限不足——留给它者 */ }
            finally { p.Dispose(); }
        }
        return killed;
    }
}
