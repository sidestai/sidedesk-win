// ============================================================================
// AppBarWindow.Shell.cs — explorer shell 可观测性集成（自 AppBarWindow.cs 拆出）
// 内容：shell 事件订阅/退订 + OnShellChanged（explorer 挂起恢复 / 死亡-重启后的 band 重处理）。
// 迁出原因：ADR-0011 巨类「只减不增」；#185 的 shell 集成若留在主文件会顶破冻结基线，
//          整块拆出以恢复基线（#274 步骤 2）。基类由主声明给出，partial 不重复 `: Window`（门禁按 `: Window` 计数）。
// ============================================================================
using System;

namespace SideDesk;

public partial class AppBarWindow
{
        /// <summary>
        /// 订阅 shell 可观测性：explorer 死亡-重启后旧 AppBar 注册表随旧 shell 消失，
        /// 需按事件重新注册；挂起恢复需重定位（见 OnShellChanged）。
        /// </summary>
        private void SubscribeShellWatcher()
        {
            Services.ExplorerShellWatcher.Start();
            Services.ExplorerShellWatcher.ShellChanged += OnShellChanged;
        }

        /// <summary>退订 shell 可观测性事件（注销 AppBar 时调用，避免悬挂订阅）。</summary>
        private void UnsubscribeShellWatcher()
        {
            Services.ExplorerShellWatcher.ShellChanged -= OnShellChanged;
        }

        /// <summary>
        /// shell 可观测性事件处理（explorer 挂起/死亡-重启的 rect 重处理入口）：
        /// Restarted——新 shell 不认识旧 band，工作区不再为本侧保留空间（最大化窗口盖住侧栏），
        ///          必须注销再注册（ABM_REMOVE+ABM_NEW+SETPOS）重建 band，注册落定自查兼盖任务栏重建滞后窗；
        /// HangRecovered——挂起期间 rcWork 可能陈旧，恢复后防抖重定位一次（SameRect 收敛，常态零副作用）。
        /// 事件由线程池线程发出，此处 marshal 回 UI 线程。
        /// </summary>
        private void OnShellChanged(Services.ExplorerShellWatcher.ShellChangeKind kind)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnShellChanged(kind)));
                return;
            }
            if (!IsAppBarRegistered) return;
            switch (kind)
            {
                case Services.ExplorerShellWatcher.ShellChangeKind.Restarted:
                    Framework.RuntimeLog.Info("AppBar", "explorer restarted, re-registering appbar to reclaim band");
                    LogEvent("ShellRestartedReRegister");
                    UnregisterAppBar();
                    RegisterAppBar();
                    break;
                case Services.ExplorerShellWatcher.ShellChangeKind.HangRecovered:
                    Framework.RuntimeLog.Info("AppBar", "explorer recovered from hang, scheduling reposition");
                    LogEvent("ShellHangRecoveredReposition");
                    SchedulePositionRefresh();
                    break;
            }
        }
}
