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

/// <summary>云同步：行级数据推送与差异检测（#333 从主文件拆出）。</summary>
public sealed partial class CloudSyncService
{
        #region 行级数据同步

        /// <summary>
        /// 通知行数据已变更（UI 编辑后调用）。防抖 2 秒后自动推送变更行到服务端。
        /// 无需指定具体模块——触发时会自动扫描所有有 ServerId 的行同步模块。
        /// </summary>
        public void NotifyRowsChanged()
        {
            var app = (SideDesk.App)System.Windows.Application.Current;
            var settings = app.AppSettings;
            // 未开启云同步：行级数据不提交服务器
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return;

            // 防抖：重置 2 秒定时器（触发非常频繁，不打日志；真正推送时才有日志）
            if (_rowPushDebounceTimer == null)
            {
                _rowPushDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _rowPushDebounceTimer.Tick += async (_, _) =>
                {
                    _rowPushDebounceTimer!.Stop();
                    // 定时器排队期间开关可能被关闭：触发时再次检查
                    if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return;
                    try
                    {
                        // 存在尚未取得 ServerId 的行同步模块（如新建模块）时，先上传结构获取 ServerId，
                        // 否则行推送会被跳过，新建模块的行数据无法实时更新到服务端
                        bool needStructure = false;
                        foreach (var win in app.WindowConfigs.Windows)
                        {
                            foreach (var p in EnumeratePanelsRecursive(win.Panels))
                            {
                                if (RowChangeTracker.IsRowSyncable(p.Type) && string.IsNullOrEmpty(p.ServerId))
                                {
                                    needStructure = true;
                                    break;
                                }
                            }
                            if (needStructure) break;
                        }
                        if (needStructure)
                        {
                            Framework.RuntimeLog.Debug("[CloudSync] unsynced modules exist, uploading structure first to obtain ServerId");
                            await UploadStructureAsync(settings, app.WindowConfigs).ConfigureAwait(false);
                        }

                        await PushAllRowsAsync(app.WindowConfigs, settings).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Framework.RuntimeLog.Debug($"[CloudSync] instant row push failed: {ex.Message}");
                    }
                };
            }
            _rowPushDebounceTimer.Stop();
            _rowPushDebounceTimer.Start();
        }

        /// <summary>提取模块的列表数据为 JSON 字符串（用于快照对比）</summary>
        private static string? GetListDataJson(PanelItem p)
        {
            object? list = p.Type switch
            {
                PanelType.StickyNotes => p.StickyNotes,
                PanelType.Notes => p.DeskNotes,
                PanelType.TodoList => p.TodoItems,
                PanelType.Timer => p.TimerItems,
                PanelType.Countdown => p.CountdownItems,
                PanelType.SignalLight => p.SignalLights,
                PanelType.Clipboard => p.ClipboardItems,
                PanelType.FileArea => p.FileItems,
                // 番茄钟仅一条行记录，包装成单元素列表参与行级差异对比；
                // 剔除计时运行状态，云同步/分享只带番茄数与时长等配置
                PanelType.Pomodoro => p.Pomodoro == null ? null : new List<JObject> { SanitizePomodoroForSync(p.Pomodoro) },
                PanelType.DataDashboard => p.DashboardItems,
                // 数字员工/好友：引用 Id 列表包装为行对象参与行级差异对比
                PanelType.DigitalEmployee => p.DigitalEmployeeIds == null ? null
                    : p.DigitalEmployeeIds.Where(id => !string.IsNullOrEmpty(id))
                        .Select(id => new DigitalEmployeeRow { Id = id!, EmployeeId = id! }).ToList(),
                PanelType.Friend => p.FriendUserIds == null ? null
                    : p.FriendUserIds.Select(id => new FriendUserRow { Id = id.ToString(), UserId = id.ToString() }).ToList(),
                PanelType.QuickGroup => p.QuickItems,
                PanelType.CheckIn => p.CheckInItems,
                _ => null
            };
            if (list == null) return null;
            return NJson.JsonConvert.SerializeObject(list, NJson.Formatting.None);
        }

        /// <summary>番茄钟行内容中不参与云同步/分享的运行状态字段（当前计时/暂停等仅本地保留）</summary>
        private static readonly string[] _pomodoroRuntimeProps = { "Mode", "RemainingSeconds", "IsRunning", "StartTime" };

        /// <summary>剔除番茄钟运行状态字段，仅保留番茄数、时长与行为配置（云同步/分享用）</summary>
        private static JObject SanitizePomodoroForSync(PomodoroSettings pom)
        {
            var jo = JObject.FromObject(pom);
            foreach (var name in _pomodoroRuntimeProps) jo.Remove(name);
            return jo;
        }

        /// <summary>获取模块列表数据的行集合（rowId -> JToken）</summary>
        private static Dictionary<string, JObject>? GetListRows(PanelItem p)
        {
            string? json = GetListDataJson(p);
            if (json == null) return null;
            try
            {
                var arr = JArray.Parse(json);
                var map = new Dictionary<string, JObject>();
                foreach (var item in arr.OfType<JObject>())
                {
                    string? id = item["Id"]?.ToString() ?? item["id"]?.ToString();
                    if (!string.IsNullOrEmpty(id)) map[id!] = item;
                }
                return map;
            }
            catch { return null; }
        }

        /// <summary>
        /// 行级推送：对比快照与当前数据，将变更行推送到服务端。
        /// 绑定同一 ServerId 的多个本地面板（如导入自己的分享做测试，原组件与导入组件共存）
        /// 会先取当前数据并集对齐后只推送一次，避免多视图互相推送删除差异清空对方数据。
        /// </summary>
        private async Task PushAllRowsAsync(WindowConfigManager mgr, Settings settings)
        {
            // 未开启云同步：行级数据不提交服务器（防御性兼顾所有调用方）
            if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return;
            if (_pushingRows) return; // 防止并发推送
            _pushingRows = true;
            try
            {
                // 收集所有支持行同步的面板（含分组子面板），按 ServerId 分组
                var groups = new Dictionary<string, List<PanelItem>>();
                foreach (var win in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                {
                    foreach (var p in EnumeratePanelsRecursive(win.Panels))
                    {
                        if (!RowChangeTracker.IsRowSyncable(p.Type)) continue;
                        if (string.IsNullOrEmpty(p.ServerId))
                        {
                            await PushPanelRows(p, settings).ConfigureAwait(false); // 内部记录日志并跳过
                            continue;
                        }
                        if (!groups.TryGetValue(p.ServerId!, out var list))
                            groups[p.ServerId!] = list = new List<PanelItem>();
                        list.Add(p);
                    }
                }

                foreach (var kv in groups)
                {
                    if (kv.Value.Count == 1)
                        await PushPanelRows(kv.Value[0], settings).ConfigureAwait(false);
                    else
                        await PushSiblingGroupAsync(kv.Value, settings).ConfigureAwait(false);
                }
            }
            finally
            {
                _pushingRows = false;
            }
        }

        private async Task PushPanelRows(PanelItem p, Settings settings)
        {
            if (!RowChangeTracker.IsRowSyncable(p.Type)) return;
            if (string.IsNullOrEmpty(p.ServerId))
            {
                Framework.RuntimeLog.Debug($"[CloudSync] row push skipped ({p.Type}): ServerId is empty (module not yet synced to server)");
                return;
            }

            string currentJson = GetListDataJson(p) ?? "[]";

            // 对比快照：无变化则静默跳过（Save/面板渲染会频繁触发本检查，跳过路径不打日志避免刷屏）
            if (_rowSnapshots.TryGetValue(p.Id, out var lastJson) && lastJson == currentJson)
            {
                return;
            }

            Framework.RuntimeLog.Debug($"[CloudSync] row push check ({p.Type}) ServerId={p.ServerId}, dataLength={currentJson.Length}");

            // 计算差异
            var oldRows = _rowSnapshots.TryGetValue(p.Id, out var snap) ? ParseRowsFromJson(snap) : new Dictionary<string, JObject>();
            var newRows = ParseRowsFromJson(currentJson);
            string rowType = RowChangeTracker.GetRowType(p.Type);

            // 查询相关行的缓存服务端 ID：更新/删除优先走 serverId 寻址
            var idMap = SideDesk.Services.LocalDbService.GetRowServerIds(
                newRows.Keys.Concat(oldRows.Keys));

            var changedRows = new List<Dictionary<string, object>>();
            var deletedRowIds = new List<string>();
            var deletedRowServerIds = new List<string>();

            // 新增/修改：新快照中有，且与旧快照不同
            foreach (var kv in newRows)
            {
                if (!oldRows.TryGetValue(kv.Key, out var oldRow) || !RowsContentEquals(oldRow, kv.Value))
                    changedRows.Add(BuildRowPayload(kv.Key, rowType, kv.Value, idMap));
            }

            // 删除：旧快照中有，新快照中无。
            // 已缓存 serverId（已同步到服务端）→ 服务端主键删除；否则 GUID 兜底（缓存缺失/旧数据）
            foreach (var key in oldRows.Keys)
            {
                if (!newRows.ContainsKey(key))
                {
                    if (idMap.TryGetValue(key, out var sids) && sids.RowServerId != null)
                        deletedRowServerIds.Add(sids.RowServerId);
                    else
                        deletedRowIds.Add(key);
                }
            }

            // 无变更则只更新快照（静默）
            if (changedRows.Count == 0 && deletedRowIds.Count == 0 && deletedRowServerIds.Count == 0)
            {
                _rowSnapshots[p.Id] = currentJson;
                return;
            }

            bool ok = await SendRowPushAsync(p.ServerId!, changedRows, deletedRowIds, deletedRowServerIds, settings);
            if (ok)
            {
                _rowSnapshots[p.Id] = currentJson;
            }
        }

        /// <summary>组装单行推送载荷：GUID 保留为新行临时身份/兜底，已缓存的 serverId 一并携带（服务端优先主键寻址）</summary>
        private static Dictionary<string, object> BuildRowPayload(string rowGuid, string rowType, JObject content,
            Dictionary<string, (string? RowServerId, string? DataServerId)> idMap)
        {
            var rowObj = new Dictionary<string, object>
            {
                ["rowId"] = rowGuid,
                ["dataId"] = rowGuid,
                ["rowType"] = rowType,
                ["content"] = content,
                ["updatedAt"] = DateTime.Now.ToString("o")
            };
            if (idMap.TryGetValue(rowGuid, out var sids))
            {
                if (sids.RowServerId != null) rowObj["rowServerId"] = sids.RowServerId;
                if (sids.DataServerId != null) rowObj["dataServerId"] = sids.DataServerId;
            }
            return rowObj;
        }

        /// <summary>推送行级变更载荷到服务端；成功返回 true</summary>
        private async Task<bool> SendRowPushAsync(string serverId, List<Dictionary<string, object>> changedRows,
            List<string> deletedRowIds, List<string> deletedRowServerIds, Settings settings)
        {
            try
            {
                var payload = new { itemServerId = serverId, rows = changedRows, deletedRowIds, deletedRowServerIds };
                string json = NJson.JsonConvert.SerializeObject(payload);
                Framework.RuntimeLog.Debug($"[CloudSync] row push POST {RowPushEndpoint}: {changedRows.Count} row changes, {deletedRowServerIds.Count} pk deletes, {deletedRowIds.Count} GUID fallback deletes");
                Framework.RuntimeLog.Debug($"[CloudSync] row push payload: {json.Substring(0, Math.Min(json.Length, 500))}");

                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, RowPushEndpoint) { Content = content };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.AccountToken);

                using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
                string respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                Framework.RuntimeLog.Debug($"[CloudSync] row push response HTTP {(int)resp.StatusCode}: {respBody.Substring(0, Math.Min(respBody.Length, 300))}");
                if (!resp.IsSuccessStatusCode) return false;

                // 业务层失败（HTTP 200 但 code≠200，如“无权操作此模块”）也视为推送失败：
                // 不更新快照，下次推送会基于原快照重新计算差异重试；若误判成功数据会永久丢失
                try
                {
                    var root = JObject.Parse(respBody);
                    int bizCode = root["code"]?.ToObject<int>() ?? 200;
                    if (bizCode != 200)
                    {
                        Framework.RuntimeLog.Debug($"[CloudSync] row push rejected by business layer: code={bizCode}, msg={root["msg"]}");
                        // 「模块不存在」：服务端模块被对账软删而本地仍存在（多窗口/多设备上报竞态）。
                        // 触发一次全量结构同步，服务端 processItems 会复活该模块；行数据不丢，后续推送重试即可成功。
                        // 60 秒节流，避免多个面板同时被拒时连环触发全量同步
                        if (root["msg"]?.ToString() == "模块不存在"
                            && (DateTime.UtcNow - _lastHealSyncUtc).TotalSeconds > 60)
                        {
                            _lastHealSyncUtc = DateTime.UtcNow;
                            _ = SyncNowAsync(silent: true);
                        }
                        return false;
                    }

                    // 回填服务端返回的行主键映射：后续更新/删除即可改走 serverId 寻址
                    if (root["data"]?["rowIds"] is JObject rowIds)
                    {
                        var entries = new List<(string, string?, string?)>();
                        foreach (var prop in rowIds.Properties())
                        {
                            string? rsid = prop.Value["rowServerId"]?.ToString();
                            string? dsid = prop.Value["dataServerId"]?.ToString();
                            if (!string.IsNullOrEmpty(prop.Name) && (rsid != null || dsid != null))
                                entries.Add((prop.Name, rsid, dsid));
                        }
                        if (entries.Count > 0)
                            SideDesk.Services.LocalDbService.SaveRowServerIds(entries);
                    }
                }
                catch { /* 响应解析失败时保持原有 HTTP 状态码判定结果 */ }
                return true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] row push failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 绑定同一 ServerId 的多个本地面板（原组件与导入组件共存场景）的推送处理：
        /// 取各视图当前数据的并集（某行在某视图快照中存在但已从该视图消失则视为删除），
        /// 与旧快照并集对比计算差异，只推送一次，推送成功后将所有视图对齐到合并结果。
        /// </summary>
        private async Task PushSiblingGroupAsync(List<PanelItem> group, Settings settings)
        {
            // 1) 解析各视图的当前数据与快照
            var currents = new List<Dictionary<string, JObject>>();
            var snaps = new List<Dictionary<string, JObject>>();
            foreach (var p in group)
            {
                currents.Add(ParseRowsFromJson(GetListDataJson(p) ?? "[]"));
                snaps.Add(_rowSnapshots.TryGetValue(p.Id, out var snapJson)
                    ? ParseRowsFromJson(snapJson)
                    : new Dictionary<string, JObject>());
            }

            // 2) 并集：优先采纳“本地有改动”（快照≠当前）的视图的行。
            //    一个视图刚编辑、另一个视图还是旧数据时，旧视图不能覆盖新编辑
            var mergedRows = new Dictionary<string, JObject>();
            for (int i = 0; i < group.Count; i++)
            {
                foreach (var kv in currents[i])
                {
                    bool modified = !snaps[i].TryGetValue(kv.Key, out var snapRow) || !RowsContentEquals(snapRow, kv.Value);
                    if (modified) mergedRows[kv.Key] = kv.Value;
                }
            }
            // 未被任何视图改动的行：各视图内容一致，任取其一补齐
            for (int i = 0; i < group.Count; i++)
            {
                foreach (var kv in currents[i])
                    if (!mergedRows.ContainsKey(kv.Key)) mergedRows[kv.Key] = kv.Value;
            }

            // 3) 删除优先：某行在某视图快照中存在但已从该视图当前数据消失，则从并集中移除
            for (int i = 0; i < group.Count; i++)
            {
                foreach (var key in snaps[i].Keys)
                    if (!currents[i].ContainsKey(key))
                        mergedRows.Remove(key);
            }

            // 4) 与各视图旧快照的并集对比计算差异
            var oldUnion = new Dictionary<string, JObject>();
            foreach (var s in snaps)
            {
                foreach (var kv in s)
                    if (!oldUnion.ContainsKey(kv.Key)) oldUnion[kv.Key] = kv.Value;
            }

            string rowType = RowChangeTracker.GetRowType(group[0].Type);

            // 查询相关行的缓存服务端 ID：更新/删除优先走 serverId 寻址
            var idMap = SideDesk.Services.LocalDbService.GetRowServerIds(
                mergedRows.Keys.Concat(oldUnion.Keys));

            var changedRows = new List<Dictionary<string, object>>();
            foreach (var kv in mergedRows)
            {
                if (!oldUnion.TryGetValue(kv.Key, out var oldRow) || !RowsContentEquals(oldRow, kv.Value))
                    changedRows.Add(BuildRowPayload(kv.Key, rowType, kv.Value, idMap));
            }

            // 删除：已缓存 serverId → 服务端主键删除；否则 GUID 兜底
            var deletedRowIds = new List<string>();
            var deletedRowServerIds = new List<string>();
            foreach (var key in oldUnion.Keys.Where(k => !mergedRows.ContainsKey(k)))
            {
                if (idMap.TryGetValue(key, out var sids) && sids.RowServerId != null)
                    deletedRowServerIds.Add(sids.RowServerId);
                else
                    deletedRowIds.Add(key);
            }

            if (changedRows.Count == 0 && deletedRowIds.Count == 0 && deletedRowServerIds.Count == 0)
            {
                AlignSiblingGroup(group, mergedRows); // 无变更：也对齐各视图数据与快照
                return;
            }

            bool ok = await SendRowPushAsync(group[0].ServerId!, changedRows, deletedRowIds, deletedRowServerIds, settings);
            if (ok)
                AlignSiblingGroup(group, mergedRows);
            // 推送失败时不对齐：下次同步会基于原快照重新计算差异并重试
        }

        /// <summary>将绑定同一模块的多个视图的数据与快照对齐到合并结果；已对齐时直接跳过，
        /// 避免保存/刷新再次触发 NotifyRowsChanged 形成循环空转。</summary>
        private void AlignSiblingGroup(List<PanelItem> group, Dictionary<string, JObject> mergedRows)
        {
            var arr = new JArray(mergedRows.Values);
            string json = arr.ToString(NJson.Formatting.None);

            // 全部视图的数据与快照均已是合并结果 → 无需对齐（避免保存/刷新再次触发 NotifyRowsChanged 形成循环空转）。
            // 用内容对比而非字符串对比：序列化往返（类型对象 ↔ JToken）的格式差异不影响判定
            bool needAlign = false;
            foreach (var p in group)
            {
                var currentArr = new JArray(ParseRowsFromJson(GetListDataJson(p) ?? "[]").Values);
                if (!RowsContentEquals(currentArr, arr))
                {
                    needAlign = true;
                    break;
                }
                if (!_rowSnapshots.TryGetValue(p.Id, out var snap)
                    || !RowsContentEquals(new JArray(ParseRowsFromJson(snap).Values), arr))
                {
                    needAlign = true;
                    break;
                }
            }
            if (!needAlign) return;

            foreach (var p in group)
            {
                ApplyListDataToPanel(p, JArray.Parse(json));
                _rowSnapshots[p.Id] = json;
            }
            Framework.RuntimeLog.Debug($"[CloudSync] aligned {group.Count} views of the same module, {mergedRows.Count} rows in total");
            System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
            {
                var app = (SideDesk.App)System.Windows.Application.Current;
                app.WindowConfigs.Save();
                app.RefreshAllMainWindows();
                // 行合并可能新增数据看板项（如分享/模板行落地）：重新登记轮询，免重启生效
                Composition.AppContainer.Resolve<DataPollingService>().SyncFromConfigs(app.WindowConfigs);
            });
        }

        #endregion
    }
