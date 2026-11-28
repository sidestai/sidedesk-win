using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Models;

namespace SideDesk.Services
{
    /// <summary>
    /// 通知动作执行器：所有 Action 均异步执行（Task.Run），UI 线程只负责关闭窗口和动画。
    /// UI 交互（弹窗/输入框/WebView）经静态回调注入（由 AppBootstrap.WireUiCallbacks 装配），
    /// 切断 Service→UI 反向依赖。
    /// </summary>
    public static class NotificationActionService
    {
        /// <summary>打开 WebView 窗口回调：(url, title)</summary>
        public static Action<string, string>? ShowWebView { get; set; }

        /// <summary>简单消息框回调：(message, title)</summary>
        public static Action<string, string>? ShowMessage { get; set; }

        /// <summary>带自定义按钮消息框回调：(title, message, buttons, context, executeAsync)</summary>
        public static Action<string, string, List<NotificationAction>, NotificationPayload?, Func<NotificationAction, NotificationPayload?, Task>>? ShowCustomMessage { get; set; }

        /// <summary>快速输入框回调：(contextTitle, placeholder, onSend)</summary>
        public static Action<string?, string, Action<string>>? ShowInputReplyDialog { get; set; }

        /// <summary>取消一次性 agent 任务回调（#435）：参数 jobId → 边车 DELETE /jobs/:id。
        /// <see cref="NotificationActionType.CancelJob"/> 经此转出，避免通知域直呼 AgentGateway 域（扇出棘轮）。</summary>
        public static Func<string, Task<bool>>? CancelJob { get; set; }
        /// <summary>
        /// 异步执行通知动作。
        /// </summary>
        /// <param name="action">要执行的动作</param>
        /// <param name="context">动作所属的通知载荷（snooze 等需要上下文）</param>
        public static async Task ExecuteAsync(NotificationAction action, NotificationPayload? context = null)
        {
            try
            {
                // 点过即已读：本地标记 + 回传服务端（红点随之更新）
                Composition.AppContainer.Resolve<NotificationSyncService>().MarkRead(context);

                // 免打扰标识（如欢迎引导）：任一入口点过即永久抑制，避免重启后同条通知再以未读复现
                if (context != null && !string.IsNullOrEmpty(context.NoticeKey)
                    && Application.Current is App app)
                {
                    app.AppSettings.DismissNotice(context.NoticeKey);
                    app.AppSettings.Save();
                }

                switch (action.ActionType)
                {
                    case NotificationActionType.OpenUrl:
                        await Task.Run(() => OpenUrl(action.GetPayloadString("url")));
                        break;

                    case NotificationActionType.OpenWebView:
                        OpenWebView(action);
                        break;

                    case NotificationActionType.OpenSettings:
                        OpenSettings(action);
                        break;

                    case NotificationActionType.OpenFile:
                        await Task.Run(() => OpenFile(action.GetPayloadString("filePath",
                            action.GetPayloadString("path"))));
                        break;

                    case NotificationActionType.ShowFileLocation:
                        await Task.Run(() => ShowFileLocation(action.GetPayloadString("filePath",
                            action.GetPayloadString("path"))));
                        break;

                    case NotificationActionType.ShowMessagebox:
                        ShowMessagebox(action, context);
                        break;

                    case NotificationActionType.RunCommand:
                        await RunCommandAsync(action);
                        break;

                    case NotificationActionType.Snooze:
                        if (context != null)
                        {
                            var minutes = action.GetPayloadNumber("snoozeInterval", 5);
                            Composition.AppContainer.Resolve<NotificationService>().Snooze(context, minutes);
                        }
                        break;

                    case NotificationActionType.InputReply:
                        ShowInputReply(action, context);
                        break;

                    case NotificationActionType.TeamApplyHandle:
                        await HandleTeamApplyAsync(action);
                        break;

                    // 兜底安装（#164）：按钮文案已写明将执行的命令与包名，点击即视为用户确认
                    case NotificationActionType.InstallAgentCli:
                        await AgentCliInstaller.InstallAndNotifyAsync();
                        break;

                    // 取消一次性 agent 任务（#435）：payload jobId → 经接缝转出（组合根注入）。
                    // 不在通知域直呼 AgentGateway 域——避免领域扇出增长（#534 gates：6→7）
                    case NotificationActionType.CancelJob:
                        if (CancelJob != null) await CancelJob(action.GetPayloadString("jobId"));
                        break;

                    case NotificationActionType.Dismiss:
                        // 关闭通知由 UI 层处理，此处无需额外操作
                        break;

                    default:
                        Framework.RuntimeLog.Debug($"[NotificationAction] unknown action type: {action.Type}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[NotificationAction] action {action.Type} error: {ex.Message}");
            }
        }

        /// <summary>打开网页</summary>
        private static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        /// <summary>在独立窗口内嵌 WebView2 打开网页（payload: url / title）</summary>
        private static void OpenWebView(NotificationAction action)
        {
            var url = action.GetPayloadString("url");
            if (string.IsNullOrWhiteSpace(url)) return;
            var title = action.GetPayloadString("title", Framework.Lang.T("common.web"));

            if (ShowWebView == null)
            {
                Framework.RuntimeLog.Warn("[NotificationAction] ShowWebView not injected; dropped");
                return;
            }
            Application.Current?.Dispatcher.InvokeAsync(() => ShowWebView(url, title));
        }

        /// <summary>打开内部设置页（支持 path/tab 参数定位页面）</summary>
        private static void OpenSettings(NotificationAction action)
        {
            var page = action.GetPayloadString("path", action.GetPayloadString("tab"));
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                var app = (App)Application.Current;
                app.OpenSettings(settingsWin =>
                {
                    if (!string.IsNullOrEmpty(page))
                        settingsWin.NavigateToPage(page);
                });
            });
        }

        /// <summary>
        /// 团队加入申请 / 邀请的审批（payload: applicationId / kind=join|invite / decision=accept|reject）。
        /// 成功后清除通知中心里的对应条目（未读红点随之更新）并刷新设置窗团队页；失败弹出后端提示语。
        /// </summary>
        private static async Task HandleTeamApplyAsync(NotificationAction action)
        {
            var applicationId = action.GetPayloadString("applicationId");
            if (string.IsNullOrWhiteSpace(applicationId)) return;

            bool isInvite = string.Equals(action.GetPayloadString("kind", "join"), "invite", StringComparison.OrdinalIgnoreCase);
            var decision = action.GetPayloadString("decision", "accept");
            bool accepted = string.Equals(decision, "accept", StringComparison.OrdinalIgnoreCase);

            var (ok, msg) = isInvite
                ? await Composition.AppContainer.Resolve<TeamService>().HandleInvitationAsync(applicationId, decision)
                : await Composition.AppContainer.Resolve<TeamService>().HandleApplicationAsync(applicationId, decision);

            if (!ok)
            {
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    if (ShowMessage != null)
                        ShowMessage(
                            string.IsNullOrEmpty(msg) ? Framework.Lang.T("common.operationFailed") : msg,
                            Framework.Lang.T("common.notice"));
                });
                return;
            }

            Framework.RuntimeLog.Debug($"[NotificationAction] team {(isInvite ? "invite" : "apply")} {applicationId} {decision}ed");
            Composition.AppContainer.Resolve<TeamNotificationService>().RemoveForApplication(applicationId);
            // 接受邀请才改变本人成员关系（需重建团队切换下拉）；管理员审批他人申请只刷新团队页列表
            (Application.Current as App)?.NotifySettingsTeamChanged(membershipChanged: isInvite && accepted);
        }

        /// <summary>打开本地文件或文件夹</summary>
        private static void OpenFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }

        /// <summary>打开文件夹并选中指定文件</summary>
        private static void ShowFileLocation(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = false
            });
        }

        /// <summary>弹出消息框（按钮列表来自 payload.buttons，点击按钮递归执行对应 action）</summary>
        private static void ShowMessagebox(NotificationAction action, NotificationPayload? context)
        {
            var title = action.GetPayloadString("title", context?.Title ?? Framework.Lang.T("common.notice"));
            var message = action.GetPayloadString("message", context?.Body ?? "");

            // 解析子按钮列表
            var subButtons = new List<NotificationAction>();
            if (action.Payload != null && action.Payload.TryGetValue("buttons", out var btnVal))
            {
                if (btnVal is Newtonsoft.Json.Linq.JArray btnArray)
                {
                    foreach (var btn in btnArray)
                    {
                        var sub = NotificationAction.FromJson(btn);
                        if (sub != null) subButtons.Add(sub);
                    }
                }
            }

            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (ShowCustomMessage == null)
                {
                    Framework.RuntimeLog.Warn("[NotificationAction] ShowCustomMessage not injected; dropped");
                    return;
                }
                ShowCustomMessage(title, message, subButtons, context, ExecuteAsync);
            });
        }

        /// <summary>执行系统命令（全程异步，不阻塞 UI）</summary>
        private static async Task RunCommandAsync(NotificationAction action)
        {
            var command = action.GetPayloadString("command");
            if (string.IsNullOrWhiteSpace(command)) return;

            var runInBackground = action.GetPayloadBool("runInBackground", true);

            await Task.Run(async () =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c {command}",
                        UseShellExecute = false,
                        CreateNoWindow = runInBackground,
                        RedirectStandardOutput = !runInBackground,
                        RedirectStandardError = !runInBackground
                    };

                    using var process = Process.Start(psi);
                    if (process != null)
                    {
                        await process.WaitForExitAsync();
                        Framework.RuntimeLog.Debug($"[NotificationAction] command finished (exit={process.ExitCode}): {command}");
                    }
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[NotificationAction] command execution failed: {ex.Message}");
                }
            });
        }

        /// <summary>快速输入框回复（类似 Slack 通知直接回复）</summary>
        private static void ShowInputReply(NotificationAction action, NotificationPayload? context)
        {
            var placeholder = action.GetPayloadString("placeholder", Framework.Lang.T("notification.typeReplyPlaceholder"));
            var replyActionId = action.GetPayloadString("replyActionId", action.Type);

            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (ShowInputReplyDialog == null)
                {
                    Framework.RuntimeLog.Warn("[NotificationAction] ShowInputReplyDialog not injected; dropped");
                    return;
                }
                ShowInputReplyDialog(context?.Title, placeholder, text =>
                {
                    _ = Composition.AppContainer.Resolve<BackendWebSocketService>().SendAsync(
                        Newtonsoft.Json.JsonConvert.SerializeObject(new
                        {
                            @event = "notification_reply",
                            data = new
                            {
                                reply_action_id = replyActionId,
                                text,
                                notification_id = context?.Id ?? ""
                            }
                        }));
                });
            });
        }
    }
}
