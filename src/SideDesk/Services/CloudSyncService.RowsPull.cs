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

/// <summary>云同步：行级拉取、合并与共享源（#333 从主文件拆出）。</summary>
public sealed partial class CloudSyncService
{
        #region 行级数据同步（拉取/合并）
        /// <summary>
        /// 行级拉取：从服务器拉取全部条目行数据并合并到本地。
        /// 团队模块全量拉取，个人模块增量拉取。
        /// </summary>
        public async Task PullAllRowsAsync(WindowConfigManager mgr, Settings settings)
        {
            // 未开启云同步：不从服务器拉取行级数据
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return;

            bool anyChanged = false;
            foreach (var win in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
            {
                foreach (var p in win.Panels)
                {
                    if (await PullPanelRows(p, settings).ConfigureAwait(false)) anyChanged = true;
                    if (p.ChildPanels != null)
                        foreach (var c in p.ChildPanels)
                            if (await PullPanelRows(c, settings).ConfigureAwait(false)) anyChanged = true;
                }
            }

            if (anyChanged)
            {
                System.Windows.Application.Current?.Dispatcher?.Invoke(() => mgr.Save());
                Framework.RuntimeLog.Debug("[CloudSync] row pull completed, local data updated");
            }
        }

        /// <summary>对单个模块做一次全量行拉取（不带 since），用于 reference 分享导入后初始化共享数据。</summary>
        public async Task<bool> PullItemFullAsync(PanelItem p)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return false;
            bool changed = await PullPanelRows(p, settings, forceFull: true).ConfigureAwait(false);
            if (changed)
                System.Windows.Application.Current?.Dispatcher?.Invoke(() => app.WindowConfigs.Save());
            return changed;
        }

        /// <summary>对单个模块做一次全量行拉取（不带 since）并按增量合并语义合并（不会整体删除未返回的本地行），用于 WS 实时刷新。</summary>
        public async Task<bool> PullItemMergeFullAsync(PanelItem p)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return false;
            bool changed = await PullPanelRows(p, settings, fullMerge: true).ConfigureAwait(false);
            if (changed)
                System.Windows.Application.Current?.Dispatcher?.Invoke(() => app.WindowConfigs.Save());
            return changed;
        }

        /// <summary>
        /// 拉取单个源模块的最新元数据（title/itemData/itemType/groupId）并写入本地 PanelItem。
        /// 用于 reference 分享收到 share_item_meta_updated 通知后刷新模块配置。
        /// 返回是否有字段变化。
        /// </summary>
        public async Task<bool> PullSharedItemMetaAsync(PanelItem p)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return false;
            if (string.IsNullOrEmpty(p.ServerId)) return false;
            try
            {
                var url = SharedItemEndpoint + $"?serverId={Uri.EscapeDataString(p.ServerId)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);
                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var root = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root["code"]?.Value<int>() != 200) return false;
                var data = root["data"] as JObject;
                if (data == null) return false;

                bool changed = false;
                var newTitle = data["title"]?.ToString();
                if (p.Title != newTitle) { p.Title = newTitle; changed = true; }
                if (data["itemData"] is JObject itemData && ApplyItemDataToPanel(p, itemData)) changed = true;
                return changed;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] PullSharedItemMetaAsync failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 拉取源窗口下所有模块结构，与入口窗口本地 Panels 做 diff：
        /// - 服务端有、本地无 → 新建 PanelItem（含分组挂载）并全量拉行；
        /// - 服务端有、本地有 → 更新元数据（Title/itemData），不动行数据；
        /// - 服务端无、本地有 → 从 Panels 移除（源模块已被属主删除）。
        /// 用于 bar 级 reference 分享收到 share_source_bar_updated(items_changed) 通知后刷新入口窗口。
        /// </summary>
        public async Task<bool> PullSharedSourceBarAsync(WindowConfig win)
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return false;
            if (string.IsNullOrEmpty(win.SourceBarId)) return false;
            try
            {
                var url = SharedBarItemsEndpoint + $"?barServerId={Uri.EscapeDataString(win.SourceBarId)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);
                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                var root = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root["code"]?.Value<int>() != 200) return false;
                if (root["data"]?["items"] is not JArray items) return false;

                bool changed = false;
                var serverIds = new HashSet<string>();
                var newPanels = new List<PanelItem>();
                var panelMap = new Dictionary<string, PanelItem>();

                // 第一遍：diff 既有面板元数据 + 收集新增面板
                foreach (var it in items.OfType<JObject>())
                {
                    var sid = it["serverId"]?.ToString();
                    if (string.IsNullOrEmpty(sid)) continue;
                    serverIds.Add(sid!);
                    PanelItem? existing = null;
                    foreach (var p in EnumeratePanelsRecursive(win.Panels))
                        if (p.ServerId == sid) { existing = p; break; }
                    if (existing != null)
                    {
                        var newTitle = it["title"]?.ToString();
                        if (existing.Title != newTitle) { existing.Title = newTitle; changed = true; }
                        if (it["itemData"] is JObject itemData && ApplyItemDataToPanel(existing, itemData)) changed = true;
                    }
                    else
                    {
                        var newPanel = BuildPanelFromServerItem(it, win);
                        // 分享属性：标记为引用导入（与 BuildReferenceWindowPanelsAsync 一致）
                        newPanel.ShareMode = win.ShareMode;
                        newPanel.ShareId = win.ShareId;
                        newPanel.ShareCode = win.ShareCode;
                        newPanel.AllowEdit = win.AllowEdit;
                        newPanel.AllowDelete = win.AllowDelete;
                        newPanel.AllowReShare = win.AllowReShare;
                        newPanels.Add(newPanel);
                        if (!string.IsNullOrEmpty(newPanel.ServerId)) panelMap[newPanel.ServerId!] = newPanel;
                        changed = true;
                    }
                }

                // 第二遍：新增面板挂到窗口（分组子模块挂到父分组，其余追加到末尾）
                foreach (var it in items.OfType<JObject>())
                {
                    var sid = it["serverId"]?.ToString();
                    if (string.IsNullOrEmpty(sid) || !panelMap.TryGetValue(sid!, out var panel)) continue;
                    string? groupId = it["groupId"]?.ToString();
                    PanelItem? parent = null;
                    if (!string.IsNullOrEmpty(groupId))
                    {
                        if (!panelMap.TryGetValue(groupId!, out parent))
                        {
                            foreach (var p in EnumeratePanelsRecursive(win.Panels))
                                if (p.ServerId == groupId) { parent = p; break; }
                        }
                    }
                    if (parent != null && !ReferenceEquals(parent, panel))
                    {
                        parent.ChildPanels ??= new List<PanelItem>();
                        parent.ChildPanels.Add(panel);
                    }
                    else
                    {
                        win.Panels.Add(panel);
                    }
                }

                // 第三遍：移除服务端已不存在的本地共享面板（仅限有 ServerId 的，不动本地自建面板）
                // 这些面板是源模块引用，本地行硬删不打墓碑：删除意图一旦上报，源模块属团队且本机是其成员时会被真删
                var revokedUids = new List<string>();
                for (int i = win.Panels.Count - 1; i >= 0; i--)
                {
                    var p = win.Panels[i];
                    if (string.IsNullOrEmpty(p.ServerId)) continue;
                    if (!serverIds.Contains(p.ServerId))
                    {
                        foreach (var c in EnumeratePanelsRecursive(new List<PanelItem> { p })) revokedUids.Add(c.Id);
                        win.Panels.RemoveAt(i);
                        changed = true;
                    }
                }
                if (revokedUids.Count > 0) LocalDbService.HardDeleteRows(null, revokedUids);

                // 第四遍：新增面板全量拉行
                foreach (var np in newPanels)
                {
                    if (RowChangeTracker.IsRowSyncable(np.Type))
                        await PullItemFullAsync(np).ConfigureAwait(false);
                }
                return changed;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] PullSharedSourceBarAsync failed: {ex.Message}");
                return false;
            }
        }

        private async Task<bool> PullPanelRows(PanelItem p, Settings settings, bool forceFull = false, bool fullMerge = false)
        {
            if (!RowChangeTracker.IsRowSyncable(p.Type)) return false;
            if (string.IsNullOrEmpty(p.ServerId)) return false;

            try
            {
                // 团队模块全量拉取，个人模块增量拉取；forceFull 强制全量（replaceAll 语义），fullMerge 全量但按合并语义（WS 实时刷新）
                string url = RowPullEndpoint + $"?itemServerId={Uri.EscapeDataString(p.ServerId!)}";
                if (!forceFull && !fullMerge && p.OwnerType != "team" && settings.LastCloudSyncTime.HasValue)
                    url += $"&since={Uri.EscapeDataString(settings.LastCloudSyncTime.Value.ToString("o"))}";

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;

                string responseJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var root = JObject.Parse(responseJson);
                if (root["code"]?.Value<int>() != 200) return false;
                var rowsArr = root["data"]?["rows"] as JArray ?? new JArray();
                // 非全量拉取时无新数据直接返回；全量拉取即使为空也要走替换逻辑（分享取消后不可见的行需从本地清除）
                if (!forceFull && rowsArr.Count == 0) return false;

                // 合并行数据到本地列表（全量拉取时整体替换）
                bool merged = MergeRowsIntoPanel(p, rowsArr, replaceAll: forceFull);
                CacheRowServerIds(rowsArr);
                return merged;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] row pull failed ({p.Type}): {ex.Message}");
                return false;
            }
        }

        /// <summary>拉取回写：将服务端返回的行主键 ID（rowServerId/dataServerId）缓存到本地 SQLite，
        /// 供后续行级操作（如按服务端主键精确删除）直接使用。</summary>
        public static void CacheRowServerIds(Newtonsoft.Json.Linq.JArray rowsArr)
        {
            var entries = new List<(string, string?, string?)>();
            foreach (var r in rowsArr.OfType<Newtonsoft.Json.Linq.JObject>())
            {
                string? rowUid = r["rowId"]?.ToString();
                if (string.IsNullOrEmpty(rowUid)) continue;
                string? rowServerId = r["rowServerId"]?.Type == Newtonsoft.Json.Linq.JTokenType.String ? r["rowServerId"]?.ToString() : null;
                string? dataServerId = r["dataServerId"]?.Type == Newtonsoft.Json.Linq.JTokenType.String ? r["dataServerId"]?.ToString() : null;
                if (rowServerId == null && dataServerId == null) continue;
                entries.Add((rowUid!, rowServerId, dataServerId));
            }
            if (entries.Count > 0)
                SideDesk.Services.LocalDbService.SaveRowServerIds(entries);
        }

        /// <summary>行内容比较（数字容忍）：服务端 JS 数字存储往返会把 36.0 规范化为 36，
        /// 而 JToken.DeepEquals 对 double/整数形态差异判不相等，导致「合并判有变更 → 再推送 →
        /// 服务端再广播」在团队多客户端间无限乒乓循环。数字一律按数值等价比较，
        /// 其余类型维持 DeepEquals 语义。</summary>
        private static bool RowsContentEquals(JToken a, JToken b)
        {
            if (a is JObject ao)
            {
                if (b is not JObject bo || ao.Count != bo.Count) return false;
                foreach (var prop in ao.Properties())
                {
                    if (!bo.TryGetValue(prop.Name, out var bValue)) return false;
                    if (!RowsContentEquals(prop.Value, bValue)) return false;
                }
                return true;
            }
            if (a is JArray aa)
            {
                if (b is not JArray ba || aa.Count != ba.Count) return false;
                for (int i = 0; i < aa.Count; i++)
                    if (!RowsContentEquals(aa[i], ba[i])) return false;
                return true;
            }
            if (a is JValue av && b is JValue bv)
            {
                bool aNum = av.Type is JTokenType.Integer or JTokenType.Float;
                bool bNum = bv.Type is JTokenType.Integer or JTokenType.Float;
                if (aNum && bNum) return NumericEquals(av, bv);
            }
            return JToken.DeepEquals(a, b);
        }

        /// <summary>Integer/Float 跨类型数值等价比较：优先 decimal 精确比较，超出范围时退回 double</summary>
        private static bool NumericEquals(JValue a, JValue b)
        {
            try
            {
                return Convert.ToDecimal(a.Value, System.Globalization.CultureInfo.InvariantCulture)
                    == Convert.ToDecimal(b.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                return Convert.ToDouble(a.Value, System.Globalization.CultureInfo.InvariantCulture)
                    == Convert.ToDouble(b.Value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>将服务端行数据合并到本地模块列表（增/改/删）；replaceAll=true 时以服务端结果整体替换（全量拉取/分享取消刷新）</summary>
        private bool MergeRowsIntoPanel(PanelItem p, JArray serverRows, bool replaceAll = false)
        {
            string? currentJson = GetListDataJson(p);
            var localRows = ParseRowsFromJson(currentJson ?? "[]");
            // 类型守卫：服务端返回模块下全部行类型，仅合并与本面板类型一致的行，
            // 防止历史错绑/残留的跨类型行被反序列化进本面板（如番茄行灌入便签变空便签）
            string expectedRowType = RowChangeTracker.GetRowType(p.Type);

            if (replaceAll)
            {
                // 整体替换：本地只保留服务端可见的活跃行（不可见的行/墓碑均移除）
                var freshRows = new Dictionary<string, JObject>();
                foreach (var rowToken in serverRows.OfType<JObject>())
                {
                    string? rowId = rowToken["rowId"]?.ToString();
                    if (string.IsNullOrEmpty(rowId)) continue;
                    string? rowType = rowToken["rowType"]?.ToString();
                    if (!string.IsNullOrEmpty(rowType) && rowType != expectedRowType) continue;
                    bool isDeleted = rowToken["deletedAt"]?.Type == JTokenType.Date
                        || (rowToken["deletedAt"]?.Type == JTokenType.String && !string.IsNullOrEmpty(rowToken["deletedAt"]?.ToString()));
                    if (isDeleted) continue;
                    var content = rowToken["content"] as JObject ?? new JObject();
                    content["Id"] = rowId;
                    freshRows[rowId!] = content;
                }
                bool changed = !RowsContentEquals(new JArray(localRows.Values), new JArray(freshRows.Values));
                if (changed)
                {
                    var freshArr = new JArray(freshRows.Values);
                    ApplyListDataToPanel(p, freshArr);
                    // 同步更新快照，避免被移除的行被误判为本地待推送变更
                    _rowSnapshots[p.Id] = freshArr.ToString(NJson.Formatting.None);
                    // 镜像到绑定同一 ServerId 的其他本地视图
                    MirrorToSiblingPanels(p, freshArr);
                }
                return changed;
            }

            bool mergeChanged = false;

            foreach (var rowToken in serverRows.OfType<JObject>())
            {
                string? rowId = rowToken["rowId"]?.ToString();
                if (string.IsNullOrEmpty(rowId)) continue;
                string? rowType = rowToken["rowType"]?.ToString();
                if (!string.IsNullOrEmpty(rowType) && rowType != expectedRowType) continue;
                bool isDeleted = rowToken["deletedAt"]?.Type == JTokenType.Date
                    || (rowToken["deletedAt"]?.Type == JTokenType.String && !string.IsNullOrEmpty(rowToken["deletedAt"]?.ToString()));

                if (isDeleted)
                {
                    // 服务端已删除 → 本地也删除
                    if (localRows.Remove(rowId!)) mergeChanged = true;
                }
                else
                {
                    var content = rowToken["content"] as JObject ?? new JObject();
                    // 确保 content 中有 Id 字段
                    content["Id"] = rowId;

                    if (localRows.TryGetValue(rowId!, out var existing))
                    {
                        // 已存在：比较 updatedAt，服务端较新则覆盖
                        if (!RowsContentEquals(existing, content))
                        {
                            localRows[rowId!] = content;
                            mergeChanged = true;
                        }
                    }
                    else
                    {
                        // 本地无 → 添加
                        localRows[rowId!] = content;
                        mergeChanged = true;
                    }
                }
            }

            if (mergeChanged)
            {
                // 将合并后的行集合写回模块列表字段
                var mergedArr = new JArray(localRows.Values);
                ApplyListDataToPanel(p, mergedArr);
                // 更新快照
                _rowSnapshots[p.Id] = mergedArr.ToString(NJson.Formatting.None);
                // 镜像到绑定同一 ServerId 的其他本地视图
                MirrorToSiblingPanels(p, mergedArr);
            }

            return mergeChanged;
        }

        /// <summary>将 JArray 行数据写回 PanelItem 的对应列表字段</summary>
        private static void ApplyListDataToPanel(PanelItem p, JArray rows)
        {
            string json = rows.ToString();
            switch (p.Type)
            {
                case PanelType.StickyNotes:
                    p.StickyNotes = NJson.JsonConvert.DeserializeObject<List<StickyNote>>(json) ?? new();
                    break;
                case PanelType.Notes:
                    p.DeskNotes = NJson.JsonConvert.DeserializeObject<List<DeskNote>>(json) ?? new();
                    break;
                case PanelType.TodoList:
                    p.TodoItems = NJson.JsonConvert.DeserializeObject<List<TodoItem>>(json) ?? new();
                    break;
                case PanelType.Timer:
                    p.TimerItems = NJson.JsonConvert.DeserializeObject<List<TimerItem>>(json) ?? new();
                    break;
                case PanelType.Countdown:
                    p.CountdownItems = NJson.JsonConvert.DeserializeObject<List<CountdownItem>>(json) ?? new();
                    break;
                case PanelType.SignalLight:
                    p.SignalLights = NJson.JsonConvert.DeserializeObject<List<SignalLightItem>>(json) ?? new();
                    break;
                case PanelType.Clipboard:
                    p.ClipboardItems = NJson.JsonConvert.DeserializeObject<List<ClipboardSavedItem>>(json) ?? new();
                    break;
                case PanelType.FileArea:
                    p.FileItems = NJson.JsonConvert.DeserializeObject<List<FileAreaItem>>(json) ?? new();
                    break;
                case PanelType.Pomodoro:
                    var pomodoros = NJson.JsonConvert.DeserializeObject<List<PomodoroSettings>>(json);
                    if (pomodoros != null && pomodoros.Count > 0)
                    {
                        var incoming = pomodoros[0];
                        // 远端行不含运行状态：保留本地计时状态，避免同步拉取/对齐打断当前计时
                        if (p.Pomodoro != null)
                        {
                            incoming.Mode = p.Pomodoro.Mode;
                            incoming.RemainingSeconds = p.Pomodoro.RemainingSeconds;
                            incoming.IsRunning = p.Pomodoro.IsRunning;
                            incoming.StartTime = p.Pomodoro.StartTime;
                        }
                        else
                        {
                            // 首次拉取（如导入分享）：剩余时间对齐时长配置，避免停留在默认值
                            incoming.RemainingSeconds = incoming.GetModeTotalSeconds();
                        }
                        p.Pomodoro = incoming;
                    }
                    break;
                case PanelType.DataDashboard:
                    p.DashboardItems = NJson.JsonConvert.DeserializeObject<List<DataDashboardItem>>(json) ?? new();
                    break;
                case PanelType.DigitalEmployee:
                    var deRows = NJson.JsonConvert.DeserializeObject<List<DigitalEmployeeRow>>(json) ?? new();
                    p.DigitalEmployeeIds = deRows.Select(r => r.EmployeeId).Where(s => !string.IsNullOrEmpty(s)).ToList();
                    break;
                case PanelType.Friend:
                    var fuRows = NJson.JsonConvert.DeserializeObject<List<FriendUserRow>>(json) ?? new();
                    p.FriendUserIds = fuRows.Select(r => r.UserId).Where(s => !string.IsNullOrEmpty(s)).ToList();
                    break;
                case PanelType.QuickGroup:
                    var quickItems = NJson.JsonConvert.DeserializeObject<List<QuickItem>>(json) ?? new();
                    QuickGroupService.SortByIndex(quickItems); // 服务端按 id 返回，需按 SortIndex 恢复用户自定义顺序
                    p.QuickItems = quickItems;
                    break;
                case PanelType.CheckIn:
                    var checkInItems = NJson.JsonConvert.DeserializeObject<List<CheckInItem>>(json) ?? new();
                    p.CheckInItems = checkInItems.OrderBy(c => c.SortIndex).ToList(); // 服务端按 id 返回，按 SortIndex 恢复顺序
                    break;
            }
        }

        private static Dictionary<string, JObject> ParseRowsFromJson(string json)
        {
            var map = new Dictionary<string, JObject>();
            try
            {
                var arr = JArray.Parse(json);
                foreach (var item in arr.OfType<JObject>())
                {
                    string? id = item["Id"]?.ToString() ?? item["id"]?.ToString();
                    if (!string.IsNullOrEmpty(id)) map[id!] = (JObject)item.DeepClone();
                }
            }
            catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"item map build failed: {ex.Message}"); }
            return map;
        }

        /// <summary>将行数据同步到绑定同一 ServerId 的其他本地面板（多视图数据保持一致，如原组件与导入组件共存）</summary>
        private void MirrorToSiblingPanels(PanelItem p, JArray rows)
        {
            try
            {
                var app = (SideDesk.App)System.Windows.Application.Current;
                if (app?.WindowConfigs == null || string.IsNullOrEmpty(p.ServerId)) return;
                string json = rows.ToString(NJson.Formatting.None);
                bool mirrored = false;
                foreach (var win in app.WindowConfigs.Windows)
                {
                    foreach (var q in EnumeratePanelsRecursive(win.Panels))
                    {
                        if (ReferenceEquals(q, p) || q.ServerId != p.ServerId) continue;
                        if (!RowChangeTracker.IsRowSyncable(q.Type)) continue;
                        ApplyListDataToPanel(q, JArray.Parse(json));
                        _rowSnapshots[q.Id] = json;
                        mirrored = true;
                    }
                }
                if (mirrored)
                {
                    Framework.RuntimeLog.Debug($"[CloudSync] mirrored row data to other views of the same module ({p.Type})");
                    app.RefreshAllMainWindows();
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] sibling view sync failed: {ex.Message}");
            }
        }

        /// <summary>递归枚举面板树（含分组子面板）</summary>
        private static IEnumerable<PanelItem> EnumeratePanelsRecursive(List<PanelItem> panels)
        {
            foreach (var p in panels)
            {
                yield return p;
                if (p.ChildPanels != null)
                    foreach (var c in EnumeratePanelsRecursive(p.ChildPanels))
                        yield return c;
            }
        }

        #endregion
    }
