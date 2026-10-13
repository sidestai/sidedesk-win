using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using NJson = Newtonsoft.Json;


namespace SideDesk.Services;

/// <summary>云同步：结构拉取与对账（#333 从主文件拆出）。</summary>
public sealed partial class CloudSyncService
{
        #region 结构拉取与对账

        /// <summary>
        /// 拉取服务端全量窗口/模块结构并增量合并到本地：
        /// 缺失的个人窗口自动补齐，已有窗口补齐缺失模块；团队窗口不自动新建（由用户主动添加）。
        /// 新建的模块收集到 <paramref name="newPanelsOut"/>，由调用方全量拉取其行数据。
        /// </summary>
        private async Task<bool> PullAndMergeStructureAsync(WindowConfigManager mgr, Settings settings, List<PanelItem> newPanelsOut, HashSet<string>? pulledItemServerIdsOut = null)
        {
            try
            {
                string url = StructurePullEndpoint;
                if (!string.IsNullOrEmpty(settings.SelectedCorpId))
                    url += $"?corpId={Uri.EscapeDataString(settings.SelectedCorpId)}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;

                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(responseJson);
                if (root["code"]?.Value<int>() != 200) return false;
                if (root["data"]?["bars"] is not JArray serverBars) return false;

                // 收集服务端全量模块 ServerId（含团队窗口），供失效共享清理判断归属
                if (pulledItemServerIdsOut != null)
                {
                    foreach (var barToken in serverBars.OfType<JObject>())
                        foreach (var itemToken in (barToken["items"] as JArray ?? new JArray()).OfType<JObject>())
                        {
                            var sid = itemToken["serverId"]?.ToString();
                            if (!string.IsNullOrEmpty(sid)) pulledItemServerIdsOut.Add(sid!);
                        }
                }

                // 本地删除墓碑：本设备已明确删除、服务端尚未确认受理的窗口/模块。
                // 拉取合并必须对它们免疫 —— 否则服务端回灌会把已删项重新建回内存，随后 Save() 的
                // upsert 复活语义（deleted_at=NULL）会抹掉墓碑，删除意图永久丢失、已删窗口在两端复活。
                // 典型触发：结构上传失败后仍继续拉取；或收到其他设备 structure_changed 通知走只拉不推。
                var (tombBars, tombItems) = LocalDbService.LoadPendingDeleteTombstones();
                var tombBarSet = new HashSet<string>(tombBars, StringComparer.Ordinal);
                var tombItemSet = new HashSet<string>(tombItems, StringComparer.Ordinal);

                bool changed = false;
                foreach (var barToken in serverBars.OfType<JObject>())
                {
                    string? barServerId = barToken["serverId"]?.ToString();
                    if (string.IsNullOrEmpty(barServerId)) continue;
                    // 已打墓碑的窗口不接受回灌：等墓碑上报确认，服务端自然不再返回它
                    if (tombBarSet.Contains(barServerId!)) continue;
                    var items = barToken["items"] as JArray ?? new JArray();

                    // 按 ServerId 查找本地窗口
                    WindowConfig? localWin = null;
                    foreach (var w in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                        if (w.ServerId == barServerId) { localWin = w; break; }

                    if (localWin == null)
                    {
                        // 团队窗口不自动创建；个人窗口直接新建并补齐模块
                        if (barToken["ownerType"]?.ToString() == "team") continue;

                        string barTitle = barToken["title"]?.ToString() ?? Framework.Lang.T("cloudDrive.cloudWindows");

                        // 认领优先：本地存在未同步（ServerId 为空）的同名个人窗口时回写 ServerId，
                        // 避免每次拉取都因匹配失败而重复新建整套窗口
                        foreach (var w in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                        {
                            if (w.ServerId == null && w.ShareMode == null && w.Name == barTitle)
                            {
                                w.ServerId = barServerId;
                                localWin = w;
                                Framework.RuntimeLog.Debug($"[CloudSync] claimed local unsynced window: {w.Name} -> {barServerId}");
                                break;
                            }
                        }

                        if (localWin == null)
                        {
                            var win = new WindowConfig
                            {
                                Id = Guid.NewGuid().ToString(),
                                ServerId = barServerId,
                                Name = barTitle,
                                OwnerType = "personal",
                            };
                            if (MergeServerItemsIntoWindow(win, items, newPanelsOut, tombItemSet) || items.Count == 0)
                            {
                                // 云端补齐的窗口同步进入两侧 dock，所有窗口顶部标签可见
                                mgr.AddToAllDocks(win);
                                changed = true;
                                Framework.RuntimeLog.Debug($"[CloudSync] restored missing window from cloud: {win.Name} ({items.Count} modules)");
                            }
                            continue;
                        }

                        // 认领成功：回写 ServerId 需持久化，防止中途失败后下次拉取再次新建
                        mgr.Save();
                        changed = true;
                    }

                    // 窗口已存在：补齐缺失模块
                    if (MergeServerItemsIntoWindow(localWin, items, newPanelsOut, tombItemSet))
                    {
                        changed = true;
                        Framework.RuntimeLog.Debug($"[CloudSync] backfilled new cloud modules for window {localWin.Name}");
                    }
                }
                return changed;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] structure pull failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 将服务端模块清单补齐到窗口（已存在 ServerId 的跳过，本地版本优先）；
        /// group 子模块（groupId 非空）挂到父分组下。返回是否有新增模块。
        /// <paramref name="deletedServerIds"/> 为本地未确认的删除墓碑，命中的模块一律跳过（不接受服务端回灌复活）。
        /// </summary>
        private static bool MergeServerItemsIntoWindow(WindowConfig win, JArray items, List<PanelItem> newPanelsOut, HashSet<string>? deletedServerIds = null)
        {
            // 收集本地已存在的模块 ServerId（含分组子项）
            var existingServerIds = new HashSet<string>();
            foreach (var p in EnumeratePanelsRecursive(win.Panels))
                if (!string.IsNullOrEmpty(p.ServerId)) existingServerIds.Add(p.ServerId!);

            // 第一遍：构建所有缺失模块
            var newPanels = new Dictionary<string, PanelItem>();
            var order = new List<JObject>();
            foreach (var itemToken in items.OfType<JObject>())
            {
                string? serverId = itemToken["serverId"]?.ToString();
                if (string.IsNullOrEmpty(serverId) || existingServerIds.Contains(serverId!)) continue;
                // 已打墓碑的模块不接受回灌（同 bar 级理由）
                if (deletedServerIds != null && deletedServerIds.Contains(serverId!)) continue;
                newPanels[serverId!] = BuildPanelFromServerItem(itemToken, win);
                order.Add(itemToken);
            }
            if (newPanels.Count == 0) return false;

            // 第二遍：分组子模块挂到父分组，其余按服务端顺序追加到窗口末尾
            foreach (var itemToken in order)
            {
                string serverId = itemToken["serverId"]!.ToString();
                var panel = newPanels[serverId];
                newPanelsOut.Add(panel);

                string? groupId = itemToken["groupId"]?.ToString();
                PanelItem? parent = null;
                if (!string.IsNullOrEmpty(groupId))
                {
                    if (!newPanels.TryGetValue(groupId!, out parent))
                    {
                        foreach (var p in EnumeratePanelsRecursive(win.Panels))
                            if (p.ServerId == groupId) { parent = p; break; }
                    }
                }

                if (parent != null)
                {
                    parent.ChildPanels ??= new List<PanelItem>();
                    parent.ChildPanels.Add(panel);
                }
                else
                {
                    win.Panels.Add(panel);
                }
            }
            return true;
        }

        /// <summary>从服务端模块结构构建 PanelItem（itemData 模块设置逐字段应用，列表数据由行级拉取另行填充）。供引用整窗口导入复用。</summary>
        internal static PanelItem BuildPanelFromServerItem(JObject item, WindowConfig win)
        {
            string itemType = item["itemType"]?.ToString() ?? "StickyNotes";
            PanelType panelType = Enum.TryParse<PanelType>(itemType, true, out var parsed) ? parsed : PanelType.StickyNotes;

            var panel = new PanelItem
            {
                Id = Guid.NewGuid().ToString(),
                ServerId = item["serverId"]?.ToString(),
                Type = panelType,
                Title = item["title"]?.ToString(),
            };

            // 团队窗口内的模块继承团队归属
            if (win.OwnerType == "team")
            {
                panel.OwnerType = "team";
                panel.TeamId = win.CorpId;
            }

            // 应用 itemData 中的模块级设置
            if (item["itemData"] is JObject data)
            {
                ApplyItemDataToPanel(panel, data);
            }
            return panel;
        }

        /// <summary>
        /// 将服务端 itemData 字段映射到既有 PanelItem 属性（反射赋值，排除元数据与行级列表字段）。
        /// 与 <see cref="BuildPanelFromServerItem"/> 中的 itemData 映射逻辑保持一致。
        /// 返回是否有字段实际发生变化（用于决定是否需要刷新 UI）。
        /// </summary>
        private static bool ApplyItemDataToPanel(PanelItem panel, JObject itemData)
        {
            bool changed = false;
            foreach (var prop in itemData.Properties())
            {
                // 元数据字段以本地为准，不允许 itemData 覆盖；
                // 行级同步类型的列表/对象已改由行表读取，服务端 itemData 中的旧快照不得回灌
                if (prop.Name is "Id" or "ServerId" or "Type" or "ChildPanels" or "Pomodoro"
                    or "StickyNotes" or "DeskNotes" or "TodoItems" or "TimerItems" or "CountdownItems"
                    or "SignalLights" or "ClipboardItems" or "FileItems"
                    or "DashboardItems" or "DigitalEmployeeIds" or "FriendUserIds" or "QuickItems"
                    or "CheckInItems") continue;
                var targetProp = panel.GetType().GetProperty(prop.Name);
                if (targetProp == null || !targetProp.CanWrite || prop.Value.Type == JTokenType.Null) continue;
                try
                {
                    var newValue = prop.Value.ToObject(targetProp.PropertyType);
                    var oldValue = targetProp.GetValue(panel);
                    if (!Equals(oldValue, newValue))
                    {
                        targetProp.SetValue(panel, newValue);
                        changed = true;
                    }
                }
                catch { /* 忽略单个字段解析失败 */ }
            }
            return changed;
        }

        /// <summary>
        /// 引用整窗口导入：按服务端返回的源模块明细在窗口内建 panels（ServerId=源 itemId，直接绑源数据），
        /// 处理分组挂载，再逐个全量拉行。行可见性/实时通知/失效清理均由服务端展开的 item 级引用记录自动接管。
        /// MainWindow 与设置页两个导入入口共用。返回建好的模块数。
        /// </summary>
        internal async Task<int> BuildReferenceWindowPanelsAsync(WindowConfig win, JArray items, string shareMode, string? shareId, string? shareCode, bool allowEdit, bool allowDelete, bool allowReShare)
        {
            var panelMap = new Dictionary<string, PanelItem>();
            var ordered = new List<(JObject token, PanelItem panel)>();
            foreach (var tok in items)
            {
                if (tok is not JObject it) continue;
                string sid = it["serverId"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(sid) || panelMap.ContainsKey(sid)) continue;
                var p = BuildPanelFromServerItem(it, win);
                // 分享属性：标记为引用导入，客户端据此拦截编辑/删除、并支持再分享判断
                p.ShareMode = shareMode;
                p.ShareId = shareId;
                p.ShareCode = shareCode;
                p.AllowEdit = allowEdit;
                p.AllowDelete = allowDelete;
                p.AllowReShare = allowReShare;
                panelMap[sid] = p;
                ordered.Add((it, p));
            }
            // 分组子模块挂到父分组，其余按服务端顺序加入窗口
            foreach (var entry in ordered)
            {
                string? gid = entry.token["groupId"]?.ToString();
                if (!string.IsNullOrEmpty(gid) && panelMap.TryGetValue(gid!, out var parent) && !ReferenceEquals(parent, entry.panel))
                {
                    parent.ChildPanels ??= new List<PanelItem>();
                    parent.ChildPanels.Add(entry.panel);
                }
                else
                {
                    win.Panels.Add(entry.panel);
                }
            }
            // 逐个全量拉行数据（PullItemFullAsync 内部按类型/ServerId 自行跳过不可同步的模块）
            foreach (var p in panelMap.Values)
                await PullItemFullAsync(p).ConfigureAwait(false);
            return panelMap.Count;
        }

        /// <summary>
        /// 启动对账时清理已失效的共享组件（弥补接收者离线时错过 share_cancelled WS 通知的场景）：
        /// 拉取当前用户仍有效的导入记录，与服务端结构比对——
        /// 1) 导入的引用窗口（有 SourceBarId）若分享已失效则整个移除；
        /// 2) 个人窗口内“不属于自己云端结构、也不在有效导入记录中”的共享面板移除（含服务端已删的残留模块）。
        /// 团队窗口不参与清理，避免误删。
        /// </summary>
        private async Task<bool> CleanupRevokedSharesAsync(WindowConfigManager mgr, Settings settings, HashSet<string> structureItemIds)
        {
            try
            {
                // 结构拉取失败时不能清理（无法判断归属，避免误删）
                if (structureItemIds.Count == 0) return false;

                using var req = new HttpRequestMessage(HttpMethod.Get, ShareImportsEndpoint);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);
                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;

                var root = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root["code"]?.Value<int>() != 200 || root["data"] is not JArray imports) return false;

                var validItemServerIds = new HashSet<string>();
                var validImportLocalIds = new HashSet<string>();
                var validSourceBarIds = new HashSet<string>();
                foreach (var imp in imports.OfType<JObject>())
                {
                    var sid = imp["itemServerId"]?.ToString();
                    if (!string.IsNullOrEmpty(sid)) validItemServerIds.Add(sid!);
                    var lid = imp["localId"]?.ToString();
                    if (!string.IsNullOrEmpty(lid)) validImportLocalIds.Add(lid!);
                    var sb = imp["sourceBarId"]?.ToString();
                    if (!string.IsNullOrEmpty(sb)) validSourceBarIds.Add(sb!);
                }

                bool changed = false;
                var removedWindowIds = new List<string>();
                // 失效引用窗口下的卡片、以及窗口内残留的共享面板，ServerId 都指向分享者的源模块：
                // 本地行必须硬删（不打墓碑），否则下次结构上传会把删除意图报到源模块上，
                // 源模块属团队且本机是其成员时服务端会判定有删除权 → 真删源模块（分享者与其他成员一起丢数据）。
                // 窗口自身保留墓碑：入口空壳归本人所有，需让服务端软删，否则下次结构拉取会把它补回来。
                var revokedItemUids = new List<string>();

                // 1) 窗口级：导入的引用窗口分享已失效 → 移除整个窗口
                for (int i = mgr.Windows.Count - 1; i >= 0; i--)
                {
                    var w = mgr.Windows[i];
                    if (string.IsNullOrEmpty(w.SourceBarId)) continue;
                    bool valid = validImportLocalIds.Contains(w.Id) || validSourceBarIds.Contains(w.SourceBarId!);
                    if (!valid)
                    {
                        foreach (var p in EnumeratePanelsRecursive(w.Panels)) revokedItemUids.Add(p.Id);
                        mgr.Windows.RemoveAt(i);
                        removedWindowIds.Add(w.Id);
                        changed = true;
                        Framework.RuntimeLog.Debug($"[CloudSync] share expired, removing imported window: {w.Name}");
                    }
                }

                // 2) 模块级：个人窗口内残留的失效共享面板
                foreach (var w in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                {
                    if (w.OwnerType == "team") continue;
                    if (RemoveRevokedSharedPanels(w.Panels, structureItemIds, validItemServerIds, validImportLocalIds, revokedItemUids))
                    {
                        changed = true;
                        Framework.RuntimeLog.Debug($"[CloudSync] share expired, cleaned leftover shared components in window {w.Name}");
                    }
                }

                if (changed)
                {
                    // 先硬删引用行再 Save：Save 内的 TombstoneMissing 找不到这些行，墓碑无从生成
                    if (revokedItemUids.Count > 0) LocalDbService.HardDeleteRows(null, revokedItemUids);
                    System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
                    {
                        mgr.Save();
                        var app = (SideDesk.App)System.Windows.Application.Current;
                        app.RemoveSharedWindowsByIds(removedWindowIds);
                    });
                }
                return changed;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] expired share cleanup failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>递归移除失效共享面板：ServerId 非空、非团队模块、不在自己云端结构、也不在有效导入记录中的面板。
        /// sink 收集被移除面板（含子面板）的本地 uid，供调用方硬删本地库行</summary>
        private static bool RemoveRevokedSharedPanels(List<PanelItem> panels, HashSet<string> structureItemIds, HashSet<string> validItemServerIds, HashSet<string> validImportLocalIds, List<string> sink)
        {
            bool removed = false;
            for (int i = panels.Count - 1; i >= 0; i--)
            {
                var p = panels[i];
                bool candidate = !string.IsNullOrEmpty(p.ServerId)
                    && p.OwnerType != "team"
                    && !structureItemIds.Contains(p.ServerId!)
                    && !validItemServerIds.Contains(p.ServerId!)
                    && !validImportLocalIds.Contains(p.Id);
                if (candidate)
                {
                    foreach (var c in EnumeratePanelsRecursive(new List<PanelItem> { p })) sink.Add(c.Id);
                    panels.RemoveAt(i);
                    removed = true;
                    continue;
                }
                if (p.ChildPanels != null)
                    removed |= RemoveRevokedSharedPanels(p.ChildPanels, structureItemIds, validItemServerIds, validImportLocalIds, sink);
            }
            return removed;
        }

        #endregion
}
