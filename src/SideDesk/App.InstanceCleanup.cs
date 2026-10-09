// ============================================================================
// App.InstanceCleanup.cs — 启动期回收其他 SideDesk 实例（自 App.xaml.cs 拆出）
// 调用点：OnStartup（test-mode 跳过，见 ADR-0004）。
// 为何拆出：ADR-0011 巨类「只减不增」——本块改动会顶破 App.xaml.cs 的冻结基线。
// 为何改语义（#532）：原实现无条件 Process.Kill()，与渲染恢复自重启链相撞——
//   渲染恢复先 Process.Start 新实例、再 Environment.Exit 旧实例；渲染线程已死时
//   Environment.Exit 可能长时间阻塞，新实例启动即把旧实例 Kill 掉，其退出码变成
//   TerminateProcess(-1) = 0xffffffff（VS 观察到的 4294967295）。
//   现在按 StaleInstancePolicy 先等旧实例自行退出，超时才判定残留并终止。
// ============================================================================
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SideDesk;

public partial class App
{
    private const string RenderRecoveryPidArgPrefix = "--render-recovery-pid=";

    /// <summary>
    /// 解析渲染恢复自重启链传入的旧实例 PID（<c>--render-recovery-pid=&lt;pid&gt;</c>）。
    /// 返回 0 表示本次启动不是渲染恢复链拉起的，回收时一律走短宽限。
    /// </summary>
    private static int ParseRenderRecoveryPid(string[]? args)
    {
        var arg = args?.FirstOrDefault(a =>
            a.StartsWith(RenderRecoveryPidArgPrefix, StringComparison.OrdinalIgnoreCase));
        if (arg == null) return 0;

        return int.TryParse(arg.AsSpan(RenderRecoveryPidArgPrefix.Length), out int pid) ? pid : 0;
    }

    /// <summary>
    /// 清理崩溃残留的 AppBar 区域：回收其他同名进程 + 重置工作区。
    /// 每个实例先按 <see cref="StaleInstancePolicy.WaitMsFor"/> 等待其自行退出
    /// （渲染恢复链的旧实例会自行 Environment.Exit(0)，等待成功即保留其退出码 0），
    /// 窗口内仍未退出才判定为残留并终止——保留原「清理残留」意图，去掉「无条件立即杀」。
    /// </summary>
    private static void CleanupStaleAppBar(int recoveryFromPid)
    {
        try
        {
            var currentPid = Environment.ProcessId;
            var others = Process.GetProcessesByName("SideDesk")
                .Where(p => p.Id != currentPid)
                .ToList();
            if (others.Count == 0) return;

            Framework.RuntimeLog.Debug(
                $"[AppBar] found {others.Count} other SideDesk instance(s), reclaiming (recovery handshake pid={recoveryFromPid})");

            foreach (var p in others)
            {
                int pid = p.Id;
                int waitMs = StaleInstancePolicy.WaitMsFor(pid, recoveryFromPid);
                try
                {
                    if (p.WaitForExit(waitMs))
                    {
                        // 正常路径：渲染恢复链的旧实例在此刻之前已自行退出，退出码保持 0
                        Framework.RuntimeLog.Info($"[AppBar] instance pid={pid} exited gracefully within {waitMs}ms");
                        continue;
                    }

                    Framework.RuntimeLog.Warn(
                        $"[AppBar] instance pid={pid} still alive after {waitMs}ms, treating as stale and terminating");
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[AppBar] reclaim instance pid={pid} failed: {ex.Message}");
                }
                finally
                {
                    p.Dispose();
                }
            }

            // 等待系统释放 AppBar 区域
            Thread.Sleep(500);

            // 重置所有显示器的工作区为完整区域
            ResetWorkArea();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[AppBar] failed to clean stale processes: {ex.Message}");
        }
    }
}
