// ============================================================================
// App.BackendWs.cs — 后端 WS 消息处理（自 App.xaml.cs 迁出）
// 迁出原因：ADR-0011 要求巨类「只减不增」，本文件为新增的 test-mode 守卫腾出空间（#30/#101）。
// 约定：新增后端 WS 相关处理一律落本文件，勿回填 App.xaml.cs（见 docs/file-map.md）。
// ============================================================================
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk;

public partial class App : Application
{
        /// <summary>
        /// 收到浏览器扩展通过 WebSocket 回传的消息。
        /// fetchResult 类型通过回调更新数据看板 UI，register 类型更新客户端元数据，其他类型弹窗提示。
        /// </summary>
        private void OnWebSocketMessageReceived(Guid clientId, string message)
        {
            Framework.RuntimeLog.Debug($"[App] ★★★ WS message received [{clientId}]: {message}");
            Dispatcher.Invoke(() =>
            {
                try
                {
                    var obj = Newtonsoft.Json.Linq.JObject.Parse(message);
                    var msgType = (string?)obj["type"];

                    if (msgType == "fetchResult")
                    {
                        var success = (bool?)obj["success"] ?? false;
                        var label = (string?)obj["label"] ?? "";
                        var value = (string?)obj["value"] ?? "";
                        var url = (string?)obj["url"] ?? "";
                        var requestId = (string?)obj["requestId"] ?? "";
                        var varKey = (string?)obj["varKey"] ?? "";
                        var error = (string?)obj["error"] ?? "";

                        Framework.RuntimeLog.Debug($"[App] fetchResult: success={success}, label={label}, value={value}, requestId={requestId}, varKey={varKey}");

                        // 回调给注册的 UI 组件（更新数据看板值）
                        if (!string.IsNullOrEmpty(requestId) && _fetchCallbacks.TryRemove(requestId, out var cb))
                        {
                            try { cb(success, value, error); } catch (Exception ex) { Framework.RuntimeLog.Debug($"[App] fetchCallback error: {ex.Message}"); }
                        }
                        else
                        {
                            // 数据轮询服务：在途拉取应答（requestId 命中）或扩展主动推送（无 requestId，按 varKey 落值）
                            DataPollingService.Instance.HandleExtensionFetchResult(requestId, varKey, success, value, error);
                        }

                        return; // fetchResult 不弹窗，由回调更新UI
                    }

                    if (msgType == "register")
                    {
                        var uniqId = (string?)obj["uniqid"] ?? "";
                        var title = (string?)obj["title"] ?? "";
                        var url = (string?)obj["url"] ?? "";
                        int? tabId = obj["tabId"] != null ? (int?)obj["tabId"] : null;
                        Services.WebSocketServerService.Instance.UpdateClientInfo(clientId, uniqId, title, url, tabId);
                        Framework.RuntimeLog.Debug($"[App] register: uniqid={uniqId}, title={title}, url={url}, tabId={tabId}");
                        // 新扩展连接：推一次数据任务清单（页面加载/刷新完成时扩展按清单取数推送）
                        DataPollingService.Instance.OnExtensionRegistered(clientId);
                        return; // register 不弹窗
                    }

                    if (msgType == "showTabResult")
                    {
                        // 点击数据项时请扩展把匹配标签页切到前台的应答
                        var requestId = (string?)obj["requestId"] ?? "";
                        var success = (bool?)obj["success"] ?? false;
                        DataPollingService.Instance.HandleExtensionShowTabResult(requestId, success);
                        return; // showTabResult 不弹窗
                    }

                    // ========== 插件编辑器桥接消息 ==========
                    if (msgType == "pluginBuild")
                    {
                        HandlePluginBuild(clientId, obj);
                        return;
                    }
                    if (msgType == "pluginList")
                    {
                        HandlePluginList(clientId);
                        return;
                    }
                    if (msgType == "pluginLoad")
                    {
                        HandlePluginLoad(clientId, obj);
                        return;
                    }
                    if (msgType == "pluginUnload")
                    {
                        HandlePluginUnload(clientId, obj);
                        return;
                    }
                    if (msgType == "pluginTest")
                    {
                        HandlePluginTest(obj);
                        return;
                    }
                    if (msgType == "pluginSave")
                    {
                        HandlePluginSave(clientId, obj);
                        return;
                    }
                    if (msgType == "pluginDevList")
                    {
                        HandlePluginDevList(clientId);
                        return;
                    }
                    if (msgType == "pluginDevLoad")
                    {
                        HandlePluginDevLoad(clientId, obj);
                        return;
                    }

                    // ========== Chrome 扩展数据看板桥接 ==========
                    if (msgType == "getBrowsers")
                    {
                        HandleGetBrowsers(clientId);
                        return;
                    }
                    if (msgType == "addDashboardItem")
                    {
                        HandleAddDashboardItem(clientId, obj);
                        return;
                    }
                    if (msgType == "getTeams")
                    {
                        HandleGetTeams(clientId);
                        return;
                    }
                    if (msgType == "getTasks")
                    {
                        // 扩展（重）连接后主动索取数据任务清单
                        DataPollingService.Instance.PushTasksToExtensions();
                        return;
                    }
                }
                catch (Exception ex) { Framework.RuntimeLog.Debug($"[App] WS message parse error: {ex.Message}"); }

                // 非 fetchResult/register 消息仅记录日志，不弹窗
                Framework.RuntimeLog.Debug($"[App] Unhandled WS message from {clientId}: {message}");
            });
        }

        /// <summary>
        /// 收到后端 WebSocket 推送的消息（好友请求、系统通知等）
        /// </summary>
        private void OnBackendWsMessage(string message)
        {
            Framework.RuntimeLog.Debug($"[App] backend WS message: {message}");
            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(message);
                var evt = (string?)obj["event"];
                var data = obj["data"] as Newtonsoft.Json.Linq.JObject;

                if (evt == "friend_request" && data != null)
                {
                    var fromName = (string?)data["fromName"] ?? Framework.Lang.T("nativePanel.unknownUser");
                    var requestId = (string?)data["requestId"] ?? "";
                    // 同步写一条进通知中心（参与服务端已读状态与红点，气泡只是瞬时提示）
                    Services.NotificationSyncService.Instance.EnqueueLiveSilent("friend_request", data);

                    Dispatcher.Invoke(() =>
                    {
                        // 逐窗口隔离：某个停靠栏面板构建通知 UI 失败时不影响其它面板与设置页刷新
                        bool anyShown = false;
                        foreach (var mw in _windows)
                        {
                            if (!mw.IsLoaded) continue;
                            try
                            {
                                mw.ShowFriendRequestNotification(fromName, requestId);
                                anyShown = true;
                            }
                            catch (Exception ex)
                            {
                                Framework.RuntimeLog.Debug($"[BackendWS] failed to show friend request notification on main window: {ex}");
                                // 降级为简单气泡通知（不走富通知卡的模板/ToolTip 构建路径）
                                try { mw.ShowBubbleNotification(Framework.Lang.TF("nativePanel.friendRequestEmoji", fromName)); anyShown = true; } catch { }
                            }
                        }
                        // 设置窗口打开时同步刷新好友请求列表（避免只弹主窗口通知、设置页看不到的问题）
                        foreach (Window w in Windows)
                        {
                            try
                            {
                                if (w is SettingsWindow sw && sw.IsLoaded)
                                    sw.OnFriendRequestReceived();
                            }
                            catch (Exception ex)
                            {
                                Framework.RuntimeLog.Debug($"[BackendWS] failed to refresh friend requests on settings window: {ex}");
                            }
                        }
                        Framework.RuntimeLog.Debug($"[BackendWS] friend_request notification handled, anyShown={anyShown}");
                    });
                }
                else if (evt == "friend_request_result" && data != null)
                {
                    // 好友请求审批结果（发起方收到）：通过/拒绝气泡；通过后好友关系变化需刷新好友列表
                    bool accepted = data["accepted"]?.ToObject<bool>() == true;
                    var friendName = (string?)data["friendName"] ?? Framework.Lang.T("nativePanel.unknownUser");
                    // 同步写进通知中心（未读亮红点，点过即已读并回传服务端）
                    Services.NotificationSyncService.Instance.EnqueueLiveSilent("friend_request_result", data);
                    Dispatcher.Invoke(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (!mw.IsLoaded) continue;
                            try
                            {
                                mw.ShowBubbleNotification(accepted
                                    ? Framework.Lang.TF("nativePanel.friendRequestApproved", friendName)
                                    : Framework.Lang.TF("nativePanel.friendRequestDeclined", friendName));
                            }
                            catch { }
                        }
                        // 设置窗口打开时刷新好友页（通过后新好友入列表；拒绝后请求列表移除该条）
                        foreach (Window w in Windows)
                        {
                            try
                            {
                                if (w is SettingsWindow sw && sw.IsLoaded)
                                    sw.OnFriendStatusChanged();
                            }
                            catch (Exception ex)
                            {
                                Framework.RuntimeLog.Debug($"[BackendWS] failed to refresh friends on settings window: {ex}");
                            }
                        }
                    });
                }
                else if (evt == "friend_online" && data != null)
                {
                    var userId = (string?)data["userId"] ?? "";
                    var userName = (string?)data["userName"] ?? Framework.Lang.T("common.friends");
                    Dispatcher.Invoke(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (!mw.IsLoaded) continue;
                            // 更新好友模块在线状态（按 encrypt2 密文匹配缓存项）
                            if (!string.IsNullOrEmpty(userId))
                                mw.UpdateFriendOnlineStatus(userId, true);
                            mw.ShowBubbleNotification(Framework.Lang.TF("nativePanel.isOnline", userName));
                        }
                        // 设置窗口打开时同步刷新好友页的在线状态点
                        foreach (Window w in Windows)
                        {
                            try
                            {
                                if (w is SettingsWindow sw && sw.IsLoaded)
                                    sw.OnFriendStatusChanged();
                            }
                            catch (Exception ex)
                            {
                                Framework.RuntimeLog.Debug($"[BackendWS] failed to refresh friend online status on settings window: {ex}");
                            }
                        }
                    });
                }
                else if (evt == "friend_offline" && data != null)
                {
                    var userId = (string?)data["userId"] ?? "";
                    var userName = (string?)data["userName"] ?? Framework.Lang.T("common.friends");
                    Dispatcher.Invoke(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (!mw.IsLoaded) continue;
                            if (!string.IsNullOrEmpty(userId))
                                mw.UpdateFriendOnlineStatus(userId, false);
                            mw.ShowBubbleNotification(Framework.Lang.TF("nativePanel.wentOffline", userName));
                        }
                        foreach (Window w in Windows)
                        {
                            try
                            {
                                if (w is SettingsWindow sw && sw.IsLoaded)
                                    sw.OnFriendStatusChanged();
                            }
                            catch (Exception ex)
                            {
                                Framework.RuntimeLog.Debug($"[BackendWS] failed to refresh friend online status on settings window: {ex}");
                            }
                        }
                    });
                }
                else if (evt == "friend_profile_updated" && data != null)
                {
                    // 好友修改了资料/头像：更新本地好友缓存中的昵称与头像并刷新好友组件
                    var userId = (string?)data["userId"] ?? "";
                    var nickName = (string?)data["nickName"];
                    var avatar = (string?)data["avatar"];
                    if (!string.IsNullOrEmpty(userId))
                    {
                        Dispatcher.Invoke(() =>
                        {
                            foreach (var mw in _windows)
                            {
                                if (mw.IsLoaded)
                                    mw.UpdateFriendProfile(userId, nickName, avatar);
                            }
                        });
                    }
                }
                else if (evt == "notification" && data != null)
                {
                    // 富通知推送：解析载荷并入队（NotificationService 负责限流/分组/显示）
                    var payload = Models.NotificationPayload.FromJson(data);
                    Services.NotificationService.Instance.Enqueue(payload);
                }
                else if (evt == "notification_progress" && data != null)
                {
                    // 进度更新快捷事件: { group_id, progress, body? }
                    var groupId = (string?)data["group_id"] ?? "";
                    var progress = (int?)data["progress"];
                    var body = (string?)data["body"];
                    Services.NotificationService.Instance.UpdateProgress(groupId, progress, body);
                }
                else if (evt == "team_row_updated" && data != null)
                {
                    // 团队模块行数据更新通知：拉取受影响模块的最新行并刷新 UI
                    var itemServerId = (string?)data["itemServerId"];
                    bool forceFull = data["forceFull"]?.ToObject<bool>() == true;
                    if (!string.IsNullOrEmpty(itemServerId))
                        _ = HandleTeamRowUpdatedAsync(itemServerId!, forceFull);
                }
                else if (evt == "share_cancelled" && data != null)
                {
                    // 属主取消分享：移除本地导入的组件（item 级）或导入的窗口（bar 级）
                    HandleShareCancelled(data);
                }
                else if (evt == "structure_changed")
                {
                    // 窗口/模块结构变更（同账号其他设备的新建/删除等操作）：拉取对账补齐本地；
                    // pushLocal=false 只拉不推，避免多设备间循环触发
                    _ = Services.CloudSyncService.Instance.ReconcileAsync(pushLocal: false);
                }
                else if (evt == "share_item_meta_updated" && data != null)
                {
                    // reference 分享：源模块元数据变更（title/itemData/type/groupId）
                    var itemServerId = (string?)data["itemServerId"];
                    if (!string.IsNullOrEmpty(itemServerId))
                        _ = HandleShareItemMetaUpdatedAsync(itemServerId!);
                }
                else if (evt == "share_source_bar_updated" && data != null)
                {
                    // bar 级 reference 分享：源窗口结构变更（模块增删/窗口消失）
                    var sourceBarId = (string?)data["sourceBarId"];
                    var action = (string?)data["action"] ?? "items_changed";
                    if (!string.IsNullOrEmpty(sourceBarId))
                        _ = HandleShareSourceBarUpdatedAsync(sourceBarId!, action);
                }
                else if (evt == "team_join_request" && data != null)
                {
                    // 团队加入申请（管理员收到）：写入通知中心（未读红点 + 卡片上直接同意/拒绝，点击主体跳设置团队页）
                    Services.TeamNotificationService.Instance.EnqueueJoinRequest(data);
                    Dispatcher.Invoke(() => NotifySettingsTeamChanged(membershipChanged: false));
                }
                else if (evt == "team_application_result" && data != null)
                {
                    // 加入申请审批结果（申请人收到）：通过/拒绝气泡；通过时成员关系变化需刷新团队切换下拉
                    bool accepted = data["accepted"]?.ToObject<bool>() == true;
                    var teamName = (string?)data["teamName"] ?? "";
                    // 同步写进通知中心（未读亮红点，点过即已读并回传服务端）
                    Services.NotificationSyncService.Instance.EnqueueLiveSilent("team_application_result", data);
                    Dispatcher.Invoke(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (!mw.IsLoaded) continue;
                            try
                            {
                                mw.ShowBubbleNotification(accepted
                                    ? Framework.Lang.TF("nativePanel.teamJoinApproved", teamName)
                                    : Framework.Lang.TF("nativePanel.teamJoinDeclined", teamName));
                            }
                            catch { }
                        }
                        NotifySettingsTeamChanged(membershipChanged: accepted);
                    });
                }
                else if (evt == "team_invite" && data != null)
                {
                    // 团队邀请（被邀请人收到）：同样进通知中心，卡片上可直接接受/拒绝
                    Services.TeamNotificationService.Instance.EnqueueInvitation(data);
                    Dispatcher.Invoke(() => NotifySettingsTeamChanged(membershipChanged: false));
                }
                else if (evt == "team_member_joined" && data != null)
                {
                    // 成员入团通知（管理员/邀请人收到）
                    var memberName = (string?)data["memberName"] ?? Framework.Lang.T("team.newMember");
                    var teamName = (string?)data["teamName"] ?? "";
                    // 同步写进通知中心（参与已读状态与红点）
                    Services.NotificationSyncService.Instance.EnqueueLiveSilent("team_member_joined", data);
                    Dispatcher.Invoke(() =>
                    {
                        foreach (var mw in _windows)
                        {
                            if (!mw.IsLoaded) continue;
                            try { mw.ShowBubbleNotification(Framework.Lang.TF("nativePanel.joinedTeam", memberName, teamName)); } catch { }
                        }
                        NotifySettingsTeamChanged(membershipChanged: false);
                    });
                }
                else if (evt == "bar_meta_updated" && data != null)
                {
                    // Web 端修改微屏元数据（当前为改名）：按 ServerId 回写本地窗口名、落盘并刷新顶部标签栏
                    var barServerId = (string?)data["barServerId"];
                    var title = (string?)data["title"];
                    if (!string.IsNullOrEmpty(barServerId) && !string.IsNullOrEmpty(title))
                    {
                        Dispatcher.Invoke(() =>
                        {
                            WindowConfig? target = null;
                            foreach (var w in WindowConfigs.Windows)
                                if (w.ServerId == barServerId) { target = w; break; }
                            if (target == null || target.Name == title) return;
                            target.Name = title!;
                            WindowConfigs.Save();
                            RefreshAllWindowTabs();
                        });
                    }
                }
                else if (evt == "team_membership_revoked" && data != null)
                {
                    // 被移出团队/退出团队/团队解散：即时清除该团队全部本地数据（窗口/卡片/云盘源/变量集/数据项）
                    var corpId = (string?)data["corpId"];
                    if (!string.IsNullOrEmpty(corpId))
                        Dispatcher.Invoke(() => PurgeTeamDataLocal(corpId!));
                }
                else if (evt == "team_item_removed" && data != null)
                {
                    // 团队卡片被作者删除或改归属其他团队：成员端即时从 bar 移除该卡片
                    var itemServerId = (string?)data["itemServerId"];
                    if (!string.IsNullOrEmpty(itemServerId))
                        Dispatcher.Invoke(() => RemoveTeamItemLocal(itemServerId!));
                }
                else if (evt == "team_bar_removed" && data != null)
                {
                    // 团队窗口被删除：成员端即时移除本地对应团队窗口
                    var teamBarServerId = (string?)data["barServerId"];
                    if (!string.IsNullOrEmpty(teamBarServerId))
                        Dispatcher.Invoke(() => RemoveTeamWindowLocal(teamBarServerId!));
                }
                else if (data != null && (evt == "team_membership_notice" || evt == "team_item_notice" || evt == "share_revoked_notice"))
                {
                    // 团队/分享类用户通知：成员操作告知 + 「内容被移除」告知
                    HandleTeamNotice(evt!, data);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] backend WS message parse error: {ex.Message}");
            }
        }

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
                Services.NotificationSyncService.Instance.EnqueueLiveSilent(evt, data);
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
            _ = Services.NotificationSyncService.Instance.SyncAsync();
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
                var teams = await Services.TeamService.Instance.ListTeamsAsync().ConfigureAwait(false);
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
                    foreach (var s in S3SourceManager.GetAll())
                        if (!string.IsNullOrEmpty(s.CorpId)) local.Add(s.CorpId!);
                    foreach (var s in WebDavSourceManager.GetAll())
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
            await Services.WebSocketServerService.Instance.SendAsync(clientId, payload);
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
                    bool changed = await Services.CloudSyncService.Instance.PullItemFullAsync(target);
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
                bool mergeChanged = await Services.CloudSyncService.Instance.PullItemMergeFullAsync(target);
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

        // ========== Chrome 扩展数据看板桥接（自 main 分支移植；ADR-0011 约定：新增后端 WS 处理落本文件） ==========

        /// <summary>处理获取浏览器列表请求：返回已注册的浏览器及其 Profile</summary>
        private async void HandleGetBrowsers(Guid clientId)
        {
            try
            {
                var browsers = ProgramRegistry.Browsers.Select(b => new
                {
                    id = b.Id,
                    name = b.Name,
                    exePath = b.ExePath,
                    profiles = b.Profiles.Select(p => new
                    {
                        id = p.Id,
                        name = p.Name,
                        directory = p.Directory
                    }).ToList()
                }).ToList();

                var response = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "browsersList",
                    browsers
                });
                await Services.WebSocketServerService.Instance.SendAsync(clientId, response);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] HandleGetBrowsers error: {ex.Message}");
                var errResponse = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "browsersList",
                    browsers = new List<object>()
                });
                await Services.WebSocketServerService.Instance.SendAsync(clientId, errResponse);
            }
        }

        /// <summary>处理获取团队列表请求：返回当前账号的团队（供扩展「所属团队/个人」下拉）</summary>
        private async void HandleGetTeams(Guid clientId)
        {
            try
            {
                var teams = await Services.TeamService.Instance.ListTeamsAsync();
                var list = (teams ?? new List<Team>())
                    .Select(t => new { id = t.Id, name = t.Name })
                    .Cast<object>()
                    .ToList();
                var response = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "teamsList",
                    teams = list
                });
                await Services.WebSocketServerService.Instance.SendAsync(clientId, response);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] HandleGetTeams error: {ex.Message}");
                var errResponse = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "teamsList",
                    teams = new List<object>()
                });
                await Services.WebSocketServerService.Instance.SendAsync(clientId, errResponse);
            }
        }

        /// <summary>
        /// 处理添加数据看板请求。
        /// v2 载荷（selectors 数组 + 看板级字段）：每个选择器建一个后台轮询数据项（变量名=VarKey），
        /// 另按看板标题/显示格式建一张展示卡片（引用首个变量），落入数据看板面板（无则新建）；
        /// 旧载荷（单选择器、无 selectors）：保持旧行为，仅建一个后台轮询项。
        /// </summary>
        private async void HandleAddDashboardItem(Guid clientId, Newtonsoft.Json.Linq.JObject obj)
        {
            try
            {
                var browserId = (string?)obj["browserId"];
                var profileId = (string?)obj["profileId"];
                var legacyLabel = (string?)obj["label"];

                // ---- 解析选择器列表：v2 多选；缺失时回退旧版单选择器字段 ----
                var isV2 = obj["selectors"] is Newtonsoft.Json.Linq.JArray;
                var selectors = new List<(string VarKey, string TargetUrl, string Selector, string SelectorType, int Refresh, string ExtractRegex, string ExtractFormat)>();
                if (isV2)
                {
                    foreach (var t in (Newtonsoft.Json.Linq.JArray)obj["selectors"]!)
                    {
                        selectors.Add((
                            ((string?)t["varKey"] ?? "").Trim(),
                            ((string?)t["targetUrl"] ?? "").Trim(),
                            ((string?)t["selector"] ?? "").Trim(),
                            ((string?)t["selectorType"] ?? "css").Trim(),
                            (int?)t["refreshInterval"] ?? 60,
                            ((string?)t["extractRegex"] ?? "").Trim(),
                            ((string?)t["extractFormat"] ?? "").Trim()));
                    }
                }
                else
                {
                    selectors.Add((
                        "",
                        ((string?)obj["targetUrl"] ?? "").Trim(),
                        ((string?)obj["selector"] ?? "").Trim(),
                        ((string?)obj["selectorType"] ?? "css").Trim(),
                        (int?)obj["refreshInterval"] ?? 60,
                        "",
                        ""));
                }

                if (isV2 && selectors.Count == 0)
                {
                    await SendAddDashboardResult(clientId, false, null, null, "at least one selector is required");
                    return;
                }
                if (selectors.Any(s => string.IsNullOrEmpty(s.TargetUrl)))
                {
                    await SendAddDashboardResult(clientId, false, null, null, "targetUrl is required");
                    return;
                }

                var teamId = (string?)obj["teamId"];
                if (string.IsNullOrEmpty(teamId)) teamId = null;
                var teamName = (string?)obj["teamName"];
                if (string.IsNullOrEmpty(teamName)) teamName = null;

                var varKeys = new List<string>();
                string? displayId = null;
                string? legacyItemId = null;
                // v2 多选器看板：同批创建的全部数据点 + 展示卡共享一个分组ID（自动开窗时同组共用一个 --new-window 窗口，多 URL = 多 tab）
                string? dashboardGroupId = isV2 ? Guid.NewGuid().ToString() : null;

                if (isV2)
                {
                    var title = ((string?)obj["title"] ?? "").Trim();
                    if (string.IsNullOrEmpty(title))
                    {
                        await SendAddDashboardResult(clientId, false, null, null, "title is required");
                        return;
                    }
                    if (selectors.Any(s => string.IsNullOrEmpty(s.VarKey) || string.IsNullOrEmpty(s.Selector)))
                    {
                        await SendAddDashboardResult(clientId, false, null, null, "varKey and selector are required for each selector entry");
                        return;
                    }
                    // 变量名唯一性：批内不重复 + 本地同作用域（全部面板 + 后台数据项）不重复
                    var dups = selectors
                        .GroupBy(s => s.VarKey, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Count() > 1)
                        .Select(g => g.Key)
                        .Concat(selectors.Where(s => IsVarKeyTakenLocally(s.VarKey, teamId)).Select(s => s.VarKey))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (dups.Count > 0)
                    {
                        await SendAddDashboardResult(clientId, false, null, null, $"variable name already exists: {string.Join(", ", dups)}");
                        return;
                    }
                    // 后端权威校验（请求失败时 CheckAsync 返回 true，不阻断）
                    foreach (var s in selectors)
                    {
                        bool available;
                        try { available = await Services.DataVariableService.Instance.CheckAsync(s.VarKey, teamId); }
                        catch { available = true; }
                        if (!available)
                        {
                            await SendAddDashboardResult(clientId, false, null, null, $"variable name already exists: {s.VarKey}");
                            return;
                        }
                    }
                }

                // ---- 后台轮询数据项：每个选择器一个（v2 带变量名） ----
                // 重复添加拦截：同一数据源（同网址+选择器，且同浏览器+Profile）已存在则拒绝；浏览器或 Profile 不一致则身份不同、允许。
                // probe 只填参与身份的字段，与 GetItemIdentity 口径一致（协议层文本沿用英文先例）
                foreach (var s in selectors)
                {
                    var probe = new Models.DataDashboardItem
                    {
                        TargetUrl = s.TargetUrl,
                        Selector = s.Selector,
                        SelectorType = s.SelectorType,
                        BrowserId = browserId,
                        ProfileId = profileId
                    };
                    if (Services.DataPollingService.Instance.IsDuplicateSource(probe))
                    {
                        await SendAddDashboardResult(clientId, false, null, null, $"same data source already added (same browser and profile): {s.TargetUrl}");
                        return;
                    }
                }
                foreach (var s in selectors)
                {
                    var item = new Models.DataDashboardItem
                    {
                        Id = Guid.NewGuid().ToString(),
                        Label = isV2 ? s.VarKey : (legacyLabel ?? ""),
                        VarKey = isV2 ? s.VarKey : null,
                        Selector = s.Selector,
                        SelectorType = s.SelectorType,
                        TargetUrl = s.TargetUrl,
                        BrowserId = browserId,
                        ProfileId = profileId,
                        TeamId = teamId,
                        TeamName = teamName,
                        RefreshIntervalSeconds = s.Refresh >= 5 ? s.Refresh : 60,
                        ExtractRegex = string.IsNullOrEmpty(s.ExtractRegex) ? null : s.ExtractRegex,
                        ExtractFormat = string.IsNullOrEmpty(s.ExtractFormat) ? null : s.ExtractFormat,
                        DashboardGroupId = dashboardGroupId
                    };
                    WindowConfigs.BackgroundDashboardItems.Add(item);
                    if (isV2) varKeys.Add(s.VarKey);
                    else legacyItemId = item.Id;
                }

                // ---- v2：展示卡片（看板标题 + 显示格式，引用首个变量），落入数据看板面板 ----
                if (isV2)
                {
                    var style = obj["style"] as Newtonsoft.Json.Linq.JObject;
                    var display = new Models.DataDashboardItem
                    {
                        Id = Guid.NewGuid().ToString(),
                        Label = ((string?)obj["title"] ?? "").Trim(),
                        RefVarKey = selectors[0].VarKey,
                        TargetUrl = selectors[0].TargetUrl, // 快照源网址（供点击卡片打开）
                        BrowserId = browserId,
                        ProfileId = profileId,
                        TeamId = teamId,
                        TeamName = teamName,
                        DashboardGroupId = dashboardGroupId,
                    };
                    if (style != null)
                    {
                        display.LabelColor = (string?)style["labelColor"] ?? "";
                        display.LabelFontSize = (double?)style["labelFontSize"] ?? 0;
                        display.LabelBold = (bool?)style["labelBold"] ?? false;
                        display.ValueColor = (string?)style["valueColor"] ?? "";
                        display.ValueFontSize = (double?)style["valueFontSize"] ?? 0;
                        display.ValueBold = (bool?)style["valueBold"] ?? false;
                        display.HorizontalAlignment = (string?)style["horizontalAlignment"] ?? "";
                        display.ValueFormat = (string?)style["valueFormat"];
                    }
                    displayId = display.Id;

                    // 复用已有数据看板面板；无则在首个微屏新建，保证看板在微屏上可见
                    var dashPanel = FindDashboardPanel();
                    if (dashPanel == null && WindowConfigs.Windows.Count > 0)
                    {
                        dashPanel = new Models.PanelItem
                        {
                            Type = Models.PanelType.DataDashboard,
                            Title = Framework.Lang.T("common.dataDashboard"),
                            DashboardItems = new List<Models.DataDashboardItem>()
                        };
                        WindowConfigs.Windows[0].Panels.Add(dashPanel);
                    }
                    if (dashPanel != null)
                    {
                        dashPanel.DashboardItems ??= new List<Models.DataDashboardItem>();
                        dashPanel.DashboardItems.Add(display);
                    }
                    else
                    {
                        // 兜底：无任何微屏窗口时落后台数据项
                        WindowConfigs.BackgroundDashboardItems.Add(display);
                    }
                }

                WindowConfigs.Save();
                Services.DataPollingService.Instance.SyncFromConfigs(WindowConfigs);
                // 面板重建须在 UI 线程执行
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    RefreshAllNativePanels();
                    // 已打开的设置窗（我的数据看板列表/模板列表）同步刷新，否则停留旧列表
                    SettingsWindow.Instance?.RefreshDashboardViews();
                }));

                await SendAddDashboardResult(clientId, true, displayId ?? legacyItemId, varKeys, null);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] HandleAddDashboardItem error: {ex.Message}");
                await SendAddDashboardResult(clientId, false, null, null, ex.Message);
            }
        }

        /// <summary>发送 addDashboardResult 响应</summary>
        private static async Task SendAddDashboardResult(Guid clientId, bool success, string? id, List<string>? varKeys, string? error)
        {
            var response = Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "addDashboardResult",
                success,
                id,
                varKeys,
                error
            });
            await Services.WebSocketServerService.Instance.SendAsync(clientId, response);
        }

        /// <summary>查找首个数据看板面板（含分组子面板），用于落扩展提交的展示卡片</summary>
        private Models.PanelItem? FindDashboardPanel()
        {
            Models.PanelItem? Visit(Models.PanelItem p)
            {
                if (p.Type == Models.PanelType.DataDashboard) return p;
                if (p.ChildPanels != null)
                    foreach (var c in p.ChildPanels)
                    {
                        var r = Visit(c);
                        if (r != null) return r;
                    }
                return null;
            }
            foreach (var w in WindowConfigs.Windows)
                foreach (var p in w.Panels)
                {
                    var r = Visit(p);
                    if (r != null) return r;
                }
            return null;
        }

        /// <summary>变量名是否已被本地同作用域（个人/团队）占用：遍历全部面板 + 后台数据项，语义与数据项设置对话框一致</summary>
        private bool IsVarKeyTakenLocally(string varKey, string? teamId)
        {
            bool Same(Models.DataDashboardItem di)
            {
                if (string.IsNullOrEmpty(di.VarKey)) return false;
                if (!string.Equals(di.VarKey, varKey, StringComparison.OrdinalIgnoreCase)) return false;
                bool diPersonal = string.IsNullOrEmpty(di.TeamId);
                bool targetPersonal = string.IsNullOrEmpty(teamId);
                return (diPersonal && targetPersonal) || (!diPersonal && !targetPersonal && di.TeamId == teamId);
            }
            bool PanelHas(Models.PanelItem p)
            {
                if (p.DashboardItems != null && p.DashboardItems.Any(Same)) return true;
                if (p.ChildPanels != null && p.ChildPanels.Any(PanelHas)) return true;
                return false;
            }
            foreach (var w in WindowConfigs.Windows)
                foreach (var p in w.Panels)
                    if (PanelHas(p)) return true;
            return WindowConfigs.BackgroundDashboardItems.Any(Same);
        }
}