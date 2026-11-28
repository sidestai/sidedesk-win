// ============================================================================
// StaleInstanceReclaimer.cs — 启动期回收其他 SideDesk 实例（自 App 类移出，见 #532）
// 为何独立成类而不是 App 的 partial：check-ui-decoupling [4/6] 按「类聚合行数」棘轮只减不增，
// App 的 partial 仍计入 App 总量（#382 明示「拆成 partial 不算拆，先拆职责」）。
// 本块是「进程级回收」职责，不依赖 App 的窗口状态，只需宿主传入一个恢复工作区的回调。
// 调用点：App.OnStartup（test-mode 跳过，见 ADR-0004）。
// 语义（#532）：先等旧实例自行退出再判残留——渲染恢复自重启链「先拉新实例、后退出旧实例」，
//   旧实例此刻可能正在 Environment.Exit；抢在其前面 Kill 会把退出码变成 0xffffffff。
// ============================================================================
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace SideDesk;

internal static class StaleInstanceReclaimer
{
    private const string RenderRecoveryPidArgPrefix = "--render-recovery-pid=";

    /// <summary>
    /// 解析渲染恢复自重启链传入的旧实例 PID（<c>--render-recovery-pid=&lt;pid&gt;</c>）。
    /// 返回 0 表示本次启动不是渲染恢复链拉起的，回收时一律走短宽限。
    /// </summary>
    internal static int ParseRenderRecoveryPid(string[]? args)
    {
        var arg = args?.FirstOrDefault(a =>
            a.StartsWith(RenderRecoveryPidArgPrefix, StringComparison.OrdinalIgnoreCase));
        if (arg == null) return 0;

        return int.TryParse(arg.AsSpan(RenderRecoveryPidArgPrefix.Length), out int pid) ? pid : 0;
    }

    /// <summary>
    /// 回收其他同名实例：先按 <see cref="StaleInstancePolicy.WaitMsFor"/> 等待其自行退出
    /// （渲染恢复链的旧实例会自行 Environment.Exit(0)，等待成功即保留其退出码 0），
    /// 窗口内仍未退出才判定为残留并终止——保留「清理残留」意图，去掉「无条件立即杀」。
    /// </summary>
    /// <param name="recoveryFromPid">渲染恢复链的上游 PID；0 表示非该链路。</param>
    /// <param name="resetWorkArea">宿主提供：重置被残留 AppBar 占用的工作区。</param>
    internal static void Reclaim(int recoveryFromPid, Action resetWorkArea)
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
            resetWorkArea();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[AppBar] failed to clean stale processes: {ex.Message}");
        }
    }
}
