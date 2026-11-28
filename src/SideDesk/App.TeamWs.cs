// ============================================================================
// App.TeamWs.cs — 团队/分享类通知与成员对账（自 App.BackendWs.cs 拆出）
// 拆出原因：ADR-0011 要求巨类「只减不增」。本文件承载团队通知写入、成员身份兜底对账与
// 团队行更新后的面板刷新；App.BackendWs.cs 只保留 WS 消息入口与后端消息分发。
// 约定：团队相关的后端 WS 处理一律落本文件。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk;

public partial class App : Application
{
        /// <summary>
        /// 团队/分享类用户通知，写入通知中心（未读红点、可回溯、点过即已读并回传服务端）+ 弹一次气泡。
        /// 同一入口承载两类语义，措辞差异由 BuildTeamNoticeText 按事件与 reason 区分：
        /// - 成员操作（新增/改名/内容修改/移动/恢复/加入团队/行数据变更）：只客观陈述「谁做了什么」；
        /// - 内容被移除（被移出团队/团队解散、卡片·微屏被作者删除或改归属、引用分享被取消）：本地数据已由配套指令
        ///   （team_membership_revoked / team_item_removed / team_bar_removed / share_cancelled）即时清除，文案说明「为什么没了」。
        /// 实时气泡与通知中心条目共用同一份文案，保证重启后从列表同步回来的文字一致。
        /// </summary>
        private void HandleTeamNotice(string evt, Newtonsoft.Json.Linq.JObject data)
        {
            try
            {
                var text = Services.NotificationSyncService.BuildTeamNoticeText(evt, data);
                if (string.IsNullOrEmpty(text)) return;
                Composition.AppContainer.Resolve<Services.NotificationSyncService>().EnqueueLiveSilent(evt, data);
                Dispatcher.Invoke(() =>
                {
                    foreach (var mw in _windows)
                    {
                        if (!mw.IsLoaded) continue;
                        try { mw.ShowBubbleNotification(text!); } catch { }
                    }
                });
                Framework.RuntimeLog.Debug($"[App] team notice shown: {evt} :: {text}");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] failed to handle team notice {evt}: {ex.Message}");
            }
        }

        /// <summary>后端 WS 连接建立：拉取服务端通知列表同步已读状态（服务端为权威源，重启后红点自动恢复；接口不可用时降级为只补团队待办）；
        /// 并对账一次团队身份，补上离线期间错过的 team_membership_revoked 推送</summary>
        private void OnBackendWsConnected()
        {
            _ = Composition.AppContainer.Resolve<Services.NotificationSyncService>().SyncAsync();
            _ = ReconcileTeamMembershipAsync();
        }

        /// <summary>
        /// 团队身份兜底对账：成员被移出时客户端可能离线/正在重启，错过 team_membership_revoked 推送后
        /// 本地团队数据会永久残留（拉取对账只补缺、不删多余），因此每次 WS 连接建立（含重连）按服务端
        /// 团队列表清理本机已无身份的团队数据。仅在列表成功取回时执行 —— 接口失败/未登录返回 null，
        /// 此时宁可保留数据也绝不误删。
        /// </summary>
        private async System.Threading.Tasks.Task ReconcileTeamMembershipAsync()
        {
            try
            {
                if (string.IsNullOrEmpty(AppSettings.AccountToken)) return;
                var teams = await Composition.AppContainer.Resolve<Services.TeamService>().ListTeamsAsync().ConfigureAwait(false);
                if (teams == null) return;
                var joined = new System.Collections.Generic.HashSet<string>(
                    teams.Where(t => !string.IsNullOrEmpty(t.Id)).Select(t => t.Id), StringComparer.Ordinal);

                // 本机带团队归属的全部 corpId：团队窗口 / 团队卡片 / 后台数据项 / 变量集 / 云盘源 / 当前选中团队
                var local = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                await Dispatcher.InvokeAsync(() =>
                {
                    foreach (var w in WindowConfigs.Windows)
                    {
                        if (w.OwnerType == "team" && !string.IsNullOrEmpty(w.CorpId)) local.Add(w.CorpId!);
                        foreach (var p in w.Panels) CollectPanelTeamIds(p, local);
                    }
                    foreach (var d in WindowConfigs.BackgroundDashboardItems)
                        if (!string.IsNullOrEmpty(d.TeamId)) local.Add(d.TeamId!);
                    foreach (var v in WindowConfigs.VariableSets)
                        if (!string.IsNullOrEmpty(v.TeamId)) local.Add(v.TeamId!);
                    foreach (var s in Composition.AppContainer.Resolve<S3SourceService>().GetAll())
                        if (!string.IsNullOrEmpty(s.CorpId)) local.Add(s.CorpId!);
                    foreach (var s in Composition.AppContainer.Resolve<WebDavSourceService>().GetAll())
                        if (!string.IsNullOrEmpty(s.CorpId)) local.Add(s.CorpId!);
                    if (!string.IsNullOrEmpty(AppSettings.SelectedCorpId)) local.Add(AppSettings.SelectedCorpId!);
                });

                foreach (var corpId in local.Where(id => !joined.Contains(id)).ToList())
                {
                    Framework.RuntimeLog.Debug($"[App] team membership lost (offline reconcile), purging corp={corpId}");
                    await Dispatcher.InvokeAsync(() => PurgeTeamDataLocal(corpId));
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] team membership reconcile failed: {ex.Message}");
            }
        }

        /// <summary>递归收集面板树中归属团队的 corpId（团队卡片可能嵌在个人窗口的分组里）</summary>
        private static void CollectPanelTeamIds(Models.PanelItem p, System.Collections.Generic.HashSet<string> sink)
        {
            if (p.OwnerType == "team" && !string.IsNullOrEmpty(p.TeamId)) sink.Add(p.TeamId!);
            if (p.ChildPanels == null) return;
            foreach (var c in p.ChildPanels) CollectPanelTeamIds(c, sink);
        }

        /// <summary>团队相关事件发生时刷新设置窗口（若打开）的团队页</summary>
        internal void NotifySettingsTeamChanged(bool membershipChanged)
        {
            foreach (Window w in Windows)
            {
                try
                {
                    if (w is SettingsWindow sw && sw.IsLoaded)
                        sw.OnTeamEventReceived(membershipChanged);
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[BackendWS] failed to refresh team page on settings window: {ex}");
                }
            }
        }

        /// <summary>
        /// 向指定 WebSocket 客户端发送关闭标签页命令
        /// </summary>
        public async void CloseWsClientTab(Guid clientId)
        {
            var payload = Newtonsoft.Json.JsonConvert.SerializeObject(new { type = "closeTab" });
            await Composition.AppContainer.Resolve<Services.WebSocketServerService>().SendAsync(clientId, payload);
        }

        /// <summary>
        /// 处理团队行更新通知：拉取受影响模块的最新行数据并刷新 UI。
        /// forceFull=true（如分享取消）：全量拉取并整体替换本地行，让不可见的行从本地消失。
        /// </summary>
        private async System.Threading.Tasks.Task HandleTeamRowUpdatedAsync(string itemServerId, bool forceFull = false)
        {
            try
            {
                var settings = AppSettings;
                if (string.IsNullOrEmpty(settings.AccountToken)) return;

                // 找到本地引用该 serverId 的模块
                Models.PanelItem? target = null;
                foreach (var win in WindowConfigs.Windows)
                {
                    target = FindPanelByServerId(win.Panels, itemServerId);
                    if (target != null) break;
                }
                if (target == null) return;

                // 强制全量：走 CloudSyncService 的全量拉取（整体替换本地行）后刷新 UI
                if (forceFull)
                {
                    bool changed = await Composition.AppContainer.Resolve<Services.CloudSyncService>().PullItemFullAsync(target);
                    Framework.RuntimeLog.Debug($"[App] forced full refresh {(changed ? "changed" : "no change")}: {target.Type}");
                    await Dispatcher.InvokeAsync(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (mw.IsLoaded)
                                mw.RefreshNativePanels();
                        }
                    });
                    return;
                }

                // 合并语义全量拉取：只增改、通过墓碑删除，不会整体删除未返回的本地行；
                // 绑定同一 ServerId 的其他视图由 CloudSyncService 内部镜像同步
                bool mergeChanged = await Composition.AppContainer.Resolve<Services.CloudSyncService>().PullItemMergeFullAsync(target);
                Framework.RuntimeLog.Debug($"[App] team row update applied: {target.Type}, {(mergeChanged ? "changed" : "no change")}");
                if (mergeChanged)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (mw.IsLoaded)
                                mw.RefreshNativePanels();
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] failed to handle team row update: {ex.Message}");
            }
        }
}
