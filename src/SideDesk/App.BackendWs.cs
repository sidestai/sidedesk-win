// ============================================================================
// App.BackendWs.cs — 后端 WS 消息处理（自 App.xaml.cs 迁出）
// 迁出原因：ADR-0011 要求巨类「只减不增」，本文件为新增的 test-mode 守卫腾出空间（#30/#101）。
// 约定：新增后端 WS 相关处理一律落本文件，勿回填 App.xaml.cs（见 docs/file-map.md）。
// ============================================================================
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
            Newtonsoft.Json.Linq.JObject obj;
            try { obj = Newtonsoft.Json.Linq.JObject.Parse(message); }
            catch (Exception ex) { Framework.RuntimeLog.Debug($"[App] WS message parse error: {ex.Message}"); return; }
            if ((string?)obj["type"] == "dashboardWindowsClosed")
            {
                DataPollingService.HandleExtensionWindowsClosed(clientId, (string?)obj["requestId"]);
                return;
            }
            Dispatcher.Invoke(() =>
            {
                try
                {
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
                            Composition.AppContainer.Resolve<DataPollingService>().HandleExtensionFetchResult(clientId, requestId, varKey, success, value, error);
                        }

                        return; // fetchResult 不弹窗，由回调更新UI
                    }

                    if (msgType == "register")
                    {
                        var uniqId = (string?)obj["uniqid"] ?? "";
                        var title = (string?)obj["title"] ?? "";
                        var url = (string?)obj["url"] ?? "";
                        int? tabId = obj["tabId"] != null ? (int?)obj["tabId"] : null;
                        Composition.AppContainer.Resolve<Services.WebSocketServerService>().UpdateClientInfo(clientId, uniqId, title, url, tabId);
                        Framework.RuntimeLog.Debug($"[App] register: uniqid={uniqId}, title={title}, url={url}, tabId={tabId}");
                        // 新扩展连接：推一次数据任务清单（页面加载/刷新完成时扩展按清单取数推送）
                        Composition.AppContainer.Resolve<DataPollingService>().OnExtensionRegistered(clientId);
                        return; // register 不弹窗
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

                    // Chrome 扩展数据看板桥接（实现在 App.DashboardWs.cs）
                    if (TryHandleDashboardMessage(msgType, clientId, obj)) return;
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
                    Composition.AppContainer.Resolve<Services.NotificationSyncService>().EnqueueLiveSilent("friend_request", data);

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
                    Composition.AppContainer.Resolve<Services.NotificationSyncService>().EnqueueLiveSilent("friend_request_result", data);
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
                    HandleFriendPresence(evt, true, data);
                }
                else if (evt == "friend_offline" && data != null)
                {
                    HandleFriendPresence(evt, false, data);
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
                    Composition.AppContainer.Resolve<Services.NotificationService>().Enqueue(payload);
                }
                else if (evt == "notification_progress" && data != null)
                {
                    // 进度更新快捷事件: { group_id, progress, body? }
                    var groupId = (string?)data["group_id"] ?? "";
                    var progress = (int?)data["progress"];
                    var body = (string?)data["body"];
                    Composition.AppContainer.Resolve<Services.NotificationService>().UpdateProgress(groupId, progress, body);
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
                    _ = Composition.AppContainer.Resolve<Services.CloudSyncService>().ReconcileAsync(pushLocal: false);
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
                    Composition.AppContainer.Resolve<Services.TeamNotificationService>().EnqueueJoinRequest(data);
                    Dispatcher.Invoke(() => NotifySettingsTeamChanged(membershipChanged: false));
                }
                else if (evt == "team_application_result" && data != null)
                {
                    // 加入申请审批结果（申请人收到）：通过/拒绝气泡；通过时成员关系变化需刷新团队切换下拉
                    bool accepted = data["accepted"]?.ToObject<bool>() == true;
                    var teamName = (string?)data["teamName"] ?? "";
                    // 同步写进通知中心（未读亮红点，点过即已读并回传服务端）
                    Composition.AppContainer.Resolve<Services.NotificationSyncService>().EnqueueLiveSilent("team_application_result", data);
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
                    Composition.AppContainer.Resolve<Services.TeamNotificationService>().EnqueueInvitation(data);
                    Dispatcher.Invoke(() => NotifySettingsTeamChanged(membershipChanged: false));
                }
                else if (evt == "team_member_joined" && data != null)
                {
                    // 成员入团通知（管理员/邀请人收到）
                    var memberName = (string?)data["memberName"] ?? Framework.Lang.T("team.newMember");
                    var teamName = (string?)data["teamName"] ?? "";
                    // 同步写进通知中心（参与已读状态与红点）
                    Composition.AppContainer.Resolve<Services.NotificationSyncService>().EnqueueLiveSilent("team_member_joined", data);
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

        // 好友最近一次上/下线状态（事件层去重）：好友端抖动重连会反复广播同态 online
        // （服务端未察觉其离线，客户端收不到 offline），同态重复不是真实状态变化（#874）
        private readonly Dictionary<string, bool> _friendPresence = new();

        /// <summary>
        /// 好友上/下线事件：更新各窗口好友模块在线状态并弹气泡提示，设置窗口打开时同步刷新好友页。
        /// 自身回声（本人断网重连/多设备登录登出时服务端向好友圈广播，好友圈含本人）不是好友的
        /// 真实状态变化：不弹提示也不触发面板全量重建（#874）。
        /// </summary>
        private void HandleFriendPresence(string evt, bool online, Newtonsoft.Json.Linq.JObject data)
        {
            var userId = (string?)data["userId"] ?? "";
            if (IsSelfPresenceEvent(userId))
            {
                Framework.RuntimeLog.Debug($"[BackendWS] {evt} self-echo ignored: {userId}");
                return;
            }
            // 同态重复事件（好友端抖动重连）：不提示也不重建面板，只有真实状态迁移才通知
            if (!string.IsNullOrEmpty(userId))
            {
                lock (_friendPresence)
                {
                    if (_friendPresence.TryGetValue(userId, out var last) && last == online)
                    {
                        Framework.RuntimeLog.Debug($"[BackendWS] {evt} duplicate presence suppressed: {userId}");
                        return;
                    }
                    _friendPresence[userId] = online;
                }
            }
            var userName = (string?)data["userName"] ?? Framework.Lang.T("common.friends");
            var bubbleKey = online ? "nativePanel.isOnline" : "nativePanel.wentOffline";
            Dispatcher.Invoke(() =>
            {
                foreach (var mw in _windows)
                {
                    if (!mw.IsLoaded) continue;
                    // 更新好友模块在线状态（按 encrypt2 密文匹配缓存项）
                    if (!string.IsNullOrEmpty(userId))
                        mw.UpdateFriendOnlineStatus(userId, online);
                    mw.ShowBubbleNotification(Framework.Lang.TF(bubbleKey, userName));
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

        /// <summary>上下线事件是否指向本人：事件 userId 与登录账号同为 encrypt2 确定性密文，可直接比对。
        /// 本人断网重连/多设备登录时服务端向好友圈广播（好友圈含本人），这类回声不是好友的真实状态变化（#874）。</summary>
        private bool IsSelfPresenceEvent(string? userId)
            => !string.IsNullOrEmpty(userId) && userId == AppSettings.AccountUserId;
}
