// ============================================================================
// App.RenderRecovery.cs — WPF 渲染线程死亡后的进程级恢复（自 App.xaml.cs 拆出）
// 内容：UCEERR_RENDERTHREADFAILURE(0x88980406) 判定 + 带环回保护的自重启动恢复。
// 迁出原因：ADR-0011 巨类「只减不增」；渲染恢复逻辑若留在主文件会顶破冻结基线，
//          整块拆出以恢复基线（#274 步骤 2）。基类由主声明给出，partial 不重复 `: Application`。
// 调用点：App_DispatcherUnhandledException（保留在 App.xaml.cs）跨文件同类调用本块方法。
// ============================================================================
using System;
using System.IO;
using System.Linq;

namespace SideDesk;

public partial class App
{
        // 渲染线程死亡后仅重启一次：DispatcherUnhandledException 会在相邻窗口消息上连发多次
        private bool _renderRecoveryInitiated;

        /// <summary>
        /// 判断异常是否为 WPF 渲染线程不可恢复失败（UCEERR_* / MIL 错误码，HRESULT 属 0x8898xxxx 段）。
        /// 渲染线程死后相邻窗口消息常以兄弟码再次抛出，故整段纳入判定而非只匹配 0x88980406。
        /// </summary>
        private static bool IsRenderThreadFailure(Exception? ex)
        {
            while (ex != null)
            {
                if (ex is System.Runtime.InteropServices.COMException com)
                {
                    uint hr = unchecked((uint)com.HResult);
                    // UCEERR_RENDERTHREADFAILURE = 0x88980406，其余 MIL/UCEERR 码同属 0x8898xxxx 段
                    if ((hr & 0xFFFF0000) == 0x88980000) return true;
                }
                ex = ex.InnerException;
            }
            return false;
        }

        /// <summary>
        /// 渲染线程死亡后的进程级恢复：重启自身还原侧栏。带重启环回保护（双层窗口，口径见 RenderRecoveryPolicy）——
        /// 突发窗口内 60s 连打满 3 次、或绝对窗口内 600s 累计满 6 次，即判定为驱动持续重置 / 死循环，
        /// 放弃重启只留证据，避免刷屏与反复拉起。
        /// </summary>
        private void RestartForRenderRecovery()
        {
            if (_renderRecoveryInitiated) return; // 只恢复一次
            _renderRecoveryInitiated = true;

            // 环回保护：跨进程用标记文件统计重启次数（重启后进程内状态会丢失）——突发窗口 + 绝对窗口双层，
            // 判定口径统一由 RenderRecoveryPolicy 给出（#532）。
            // 放在 SideDesk 目录而非 Logs：ClearDebugLogsOnStartup 每次启动会清空 Logs 下非豁免文件，
            // 标记若在其中会被新进程启动即删掉，导致计数永远归零、环回保护失效。
            string markerPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "render-recovery.marker");
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            string? markerContent = null;
            try
            {
                if (File.Exists(markerPath)) markerContent = File.ReadAllText(markerPath);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"Render marker read failed: {ex.Message}");
            }

            // 判定收敛口径统一由 RenderRecoveryPolicy 给出（突发窗口 + 绝对窗口双层，见 #532）
            var decision = RenderRecoveryPolicy.Decide(markerContent, nowUnix);
            if (!decision.AllowRestart)
            {
                Framework.RuntimeLog.Error("Render",
                    $"render thread failure repeated (burst={decision.Next.BurstCount}/{RenderRecoveryPolicy.MaxRestartsPerBurst} in {RenderRecoveryPolicy.BurstWindowSeconds}s, " +
                    $"window={decision.Next.WindowCount}/{RenderRecoveryPolicy.MaxRestartsPerWindow} in {RenderRecoveryPolicy.AbsoluteWindowSeconds}s), " +
                    "suppressing auto-restart to avoid loop (check GPU driver / display transition)");
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
                File.WriteAllText(markerPath, RenderRecoveryPolicy.Serialize(decision.Next));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"Render marker write failed: {ex.Message}");
            }

            Framework.RuntimeLog.Warn("Render",
                "render thread failure (UCEERR_RENDERTHREADFAILURE) — WPF render thread unrecoverable in-process; restarting to restore sidebar");

            // 先注销 AppBar + 恢复工作区（渲染线程已死，勿触碰 WPF 窗口对象，仅走 Win32 注销），
            // 避免退出后工作区残留 band；新进程启动时的 StaleInstanceReclaimer 再兜底一次。
            try
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                foreach (var w in _windows.ToList())
                    w.UnregisterAppBar();
                _windows.Clear();
                RestoreWorkAreaOnExit();
            }
            catch { }

            // 拉起新实例，随后硬退出本进程（Environment.Exit 不走 OnExit 的 WPF 关停链路，渲染线程已死无法优雅关闭）。
            // 命令行带上本进程 PID 作为握手凭据：新实例的启动期回收据此识别「自重启的上游」，
            // 改为等其自行退出而非立即 Kill——渲染线程已死时 Environment.Exit 可能长时间阻塞，
            // 抢在其前面 Kill 会让本进程退出码变成 TerminateProcess(-1)=0xffffffff（#532）。
            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe))
                {
                    Framework.RuntimeLog.Error("Render", "cannot resolve exe path, abort render-recovery restart");
                    return;
                }

                var psi = new System.Diagnostics.ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Arguments = $"--render-recovery-pid={Environment.ProcessId}",
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Error("Render", $"failed to relaunch after render thread failure: {ex.Message}");
                return;
            }

            Environment.Exit(0);
        }
}
