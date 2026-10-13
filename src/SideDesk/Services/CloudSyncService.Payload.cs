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

/// <summary>云同步：结构化载荷构建与 ServerId 映射（#333 从主文件拆出）。</summary>
public sealed partial class CloudSyncService
{
        #region 云同步结构化载荷

        /// <summary>云同步上传的 bar（窗口）DTO</summary>
        private class SyncBar
        {
            [NJson.JsonProperty("localId")] public string LocalId { get; set; } = "";
            [NJson.JsonProperty("serverId")] public string? ServerId { get; set; }  // 已同步过的带服务器 ID（供服务器去重/更新）；null 时省略
            [NJson.JsonProperty("name")] public string Name { get; set; } = "";
            [NJson.JsonProperty("bgColor")] public string? BGColor { get; set; }
            [NJson.JsonProperty("ownerType")] public string? OwnerType { get; set; }  // 归属类型: personal/team
            [NJson.JsonProperty("corpId")] public string? CorpId { get; set; }           // 所属团队ID（服务端加密串，后端解析）
            [NJson.JsonProperty("items")] public List<SyncItem> Items { get; set; } = new();
        }

        /// <summary>云同步上传的 item（模块）DTO；group 的子项放在 <see cref="Items"/>（仅一层）</summary>
        private class SyncItem
        {
            [NJson.JsonProperty("localId")] public string LocalId { get; set; } = "";
            [NJson.JsonProperty("serverId")] public string? ServerId { get; set; }  // 已同步过的带服务器 ID（供服务器去重/更新）；null 时省略
            [NJson.JsonProperty("type")] public string Type { get; set; } = "";
            [NJson.JsonProperty("title")] public string? Title { get; set; }
            [NJson.JsonProperty("bgColor")] public string? BGColor { get; set; }
            [NJson.JsonProperty("corpId")] public string? CorpId { get; set; }           // 所属团队ID（服务端加密串，null=个人）
            [NJson.JsonProperty("data")] public JObject Data { get; set; } = new();
            [NJson.JsonProperty("items")] public List<SyncItem>? Items { get; set; }
        }

        /// <summary>云同步上传的数据看板变量 DTO（key-value，团队/个人作用域）。一个数据项可对应多个变量。</summary>
        private class SyncVariable
        {
            [NJson.JsonProperty("itemLocalId")] public string? ItemLocalId { get; set; }
            [NJson.JsonProperty("varKey")] public string VarKey { get; set; } = "";
            [NJson.JsonProperty("varValue")] public string? VarValue { get; set; }
            [NJson.JsonProperty("label")] public string? Label { get; set; }
            [NJson.JsonProperty("corpId")] public string? CorpId { get; set; }  // 团队ID（服务端加密串，null=个人）
        }

        /// <summary>云同步上传的数据看板数据项配置 DTO（名称/网址/选择器/间隔/浏览器/团队归属）。</summary>
        private class SyncDataItem
        {
            [NJson.JsonProperty("itemLocalId")] public string? ItemLocalId { get; set; }
            [NJson.JsonProperty("label")] public string? Label { get; set; }
            [NJson.JsonProperty("targetUrl")] public string? TargetUrl { get; set; }
            [NJson.JsonProperty("selector")] public string? Selector { get; set; }
            [NJson.JsonProperty("selectorType")] public string? SelectorType { get; set; }  // xpath/css/regex/js（空=旧版自动识别）
            [NJson.JsonProperty("refreshInterval")] public int? RefreshInterval { get; set; }
            [NJson.JsonProperty("browserId")] public string? BrowserId { get; set; }
            [NJson.JsonProperty("profileId")] public string? ProfileId { get; set; }
            [NJson.JsonProperty("templateId")] public string? TemplateId { get; set; }
            [NJson.JsonProperty("corpId")] public string? CorpId { get; set; }  // 团队ID（服务端加密串，null=个人）
        }

        /// <summary>云同步上传的数据看板变量集 DTO（多变量聚合配置，团队/个人作用域）。</summary>
        private class SyncVariableSet
        {
            [NJson.JsonProperty("varKey")] public string VarKey { get; set; } = "";
            [NJson.JsonProperty("op")] public string? Op { get; set; }
            [NJson.JsonProperty("sourceKeys")] public List<string>? SourceKeys { get; set; }
            [NJson.JsonProperty("pattern")] public string? Pattern { get; set; }
            [NJson.JsonProperty("corpId")] public string? CorpId { get; set; }  // 团队ID（服务端加密串，null=个人）
        }

        private static readonly NJson.JsonSerializerSettings _syncPayloadSettings = new()
        {
            NullValueHandling = NJson.NullValueHandling.Ignore
        };

        /// <summary>
        /// 本客户端声明的云同步结构协议版本。
        /// 2 = 上报显式删除墓碑（deletedBars/deletedItems），服务端只按墓碑删，不再做「缺席即删除」对账。
        /// </summary>
        public const int SyncProtocolVersion = 2;

        /// <summary>
        /// 构建云同步结构化上传载荷：{ app, machine, corpId, syncedAt, syncProtocol, bars[], deletedBars[], deletedItems[] }。
        /// bar 含 localId/name/bgColor/items；item 含 localId/type/title/bgColor/data，
        /// group 类型的 item 额外带一层子项（items）。
        /// </summary>
        public static string BuildSyncPayloadJson(WindowConfigManager mgr, bool indented = false,
            IReadOnlyList<string>? deletedBars = null, IReadOnlyList<string>? deletedItems = null)
        {
            // 同一 ServerId 模块出现在多个窗口时（自导入 reference 共存：原窗口 + 导入视图），
            // 上传只保留第一个窗口中的条目，后续窗口跳过：避免服务端把模块归属在窗口间
            // 来回挪动（最后上传的窗口生效），导致对账拉取时另一窗口反复“补齐”出重复模块。
            var emittedServerIds = new HashSet<string>();
            var bars = new List<SyncBar>();
            foreach (var win in mgr.Windows.ToList()) // 快照：后台线程遍历期间 UI 线程可能增删 Windows
                bars.Add(BuildSyncBar(win, emittedServerIds));

            // 收集所有数据看板变量（设置了变量名的数据项；含不绑定面板的后台数据项）
            var variables = new List<SyncVariable>();
            foreach (var win in mgr.Windows.ToList()) // 快照：同上
                foreach (var p in win.Panels)
                    CollectVariables(p, variables);
            foreach (var di in mgr.BackgroundDashboardItems)
                CollectVariableFromItem(di, variables);

            // 收集所有数据看板数据项配置（全量，后端结构化记录；含后台数据项）
            var dataItems = new List<SyncDataItem>();
            foreach (var win in mgr.Windows.ToList()) // 快照：同上
                foreach (var p in win.Panels)
                    CollectDataItems(p, dataItems);
            foreach (var di in mgr.BackgroundDashboardItems)
                CollectDataItemFromItem(di, dataItems);

            // 收集变量集配置（多变量聚合；团队归属透传加密串，空=个人）
            var variableSets = new List<SyncVariableSet>();
            foreach (var s in mgr.VariableSets)
            {
                variableSets.Add(new SyncVariableSet
                {
                    VarKey = s.VarKey,
                    Op = s.Op,
                    SourceKeys = s.SourceKeys,
                    Pattern = string.IsNullOrEmpty(s.Pattern) ? null : s.Pattern,
                    CorpId = string.IsNullOrEmpty(s.TeamId) ? null : s.TeamId,
                });
            }

            // 当前选中的团队 ID（个人模式为 null，由后端自行处理）
            string? corpId = null;
            try
            {
                var app = (SideDesk.App)System.Windows.Application.Current;
                corpId = app?.AppSettings?.SelectedCorpId;
            }
            catch (Exception ex) { Framework.RuntimeLog.Warn("CloudSync", $"read SelectedCorpId failed: {ex.Message}"); }

            var payload = new
            {
                app = "SideDesk",
                machine = Environment.MachineName,
                corpId,
                syncedAt = DateTime.Now.ToString("o"),
                // 必须显式声明协议版本，不能靠 deletedBars 是否存在来判断：
                // 新客户端恰好没有待上报墓碑时该列表为空，服务端会误判为旧客户端并退回缺席对账，
                // 等于又把「不完整视图」当成了删除意图
                syncProtocol = SyncProtocolVersion,
                bars,
                deletedBars = deletedBars ?? Array.Empty<string>(),
                deletedItems = deletedItems ?? Array.Empty<string>(),
                variables,
                dataItems,
                variableSets
            };
            return NJson.JsonConvert.SerializeObject(payload,
                indented ? NJson.Formatting.Indented : NJson.Formatting.None,
                _syncPayloadSettings);
        }

        /// <summary>递归收集面板（含分组子面板）内设置了变量名的数据看板项，转为 SyncVariable。</summary>
        private static void CollectVariables(PanelItem p, List<SyncVariable> vars)
        {
            if (p.DashboardItems != null)
                foreach (var di in p.DashboardItems)
                    CollectVariableFromItem(di, vars);
            if (p.ChildPanels != null)
                foreach (var c in p.ChildPanels)
                    CollectVariables(c, vars);
        }

        /// <summary>将单个设置了变量名的数据项转为 SyncVariable（面板项与后台数据项共用）。</summary>
        private static void CollectVariableFromItem(DataDashboardItem di, List<SyncVariable> vars)
        {
            if (string.IsNullOrEmpty(di.VarKey)) return;
            var v = new SyncVariable
            {
                ItemLocalId = di.Id,
                VarKey = di.VarKey,
                VarValue = di.Value,
                Label = di.Label,
            };
            // 团队ID：数据项归属的团队（服务端加密串，个人则为 null）
            if (!string.IsNullOrEmpty(di.TeamId))
                v.CorpId = di.TeamId;
            vars.Add(v);
        }

        /// <summary>递归收集面板（含分组子面板）内所有数据看板数据项的配置，转为 SyncDataItem。</summary>
        private static void CollectDataItems(PanelItem p, List<SyncDataItem> items)
        {
            if (p.DashboardItems != null)
                foreach (var di in p.DashboardItems)
                    CollectDataItemFromItem(di, items);
            if (p.ChildPanels != null)
                foreach (var c in p.ChildPanels)
                    CollectDataItems(c, items);
        }

        /// <summary>将单个数据看板数据项配置转为 SyncDataItem（面板项与后台数据项共用）。</summary>
        private static void CollectDataItemFromItem(DataDashboardItem di, List<SyncDataItem> items)
        {
            var it = new SyncDataItem
            {
                ItemLocalId = di.Id,
                Label = di.Label,
                TargetUrl = di.TargetUrl,
                Selector = di.Selector,
                SelectorType = string.IsNullOrEmpty(di.SelectorType) ? null : di.SelectorType,
                RefreshInterval = di.RefreshIntervalSeconds,
                BrowserId = di.BrowserId,
                ProfileId = di.ProfileId,
                TemplateId = di.TemplateId,
            };
            // 团队ID：数据项归属的团队（服务端加密串，个人则为 null）
            if (!string.IsNullOrEmpty(di.TeamId))
                it.CorpId = di.TeamId;
            items.Add(it);
        }

        /// <summary>将单个窗口配置转为 SyncBar（含其全部模块）。</summary>
        private static SyncBar BuildSyncBar(WindowConfig win, HashSet<string>? emittedServerIds = null)
        {
            emittedServerIds ??= new HashSet<string>();
            var bar = new SyncBar { LocalId = win.Id, ServerId = win.ServerId, Name = win.Name, BGColor = win.BGColor, OwnerType = win.OwnerType != "personal" ? win.OwnerType : null };
            // 团队 ID 为服务端加密串，直接透传，由后端解析
            if (win.OwnerType == "team" && !string.IsNullOrEmpty(win.CorpId))
                bar.CorpId = win.CorpId;
            foreach (var p in win.Panels)
            {
                var item = BuildSyncItem(p, isInsideGroup: false, emittedServerIds);
                if (item != null) bar.Items.Add(item);
            }
            return bar;
        }

        /// <summary>将单个模块转为 SyncItem；group 的子项仅展开一层（group 内不再嵌套 group）。
        /// 共享 ServerId 已在前面窗口上传过时返回 null（跳过）。</summary>
        private static SyncItem? BuildSyncItem(PanelItem p, bool isInsideGroup, HashSet<string> emittedServerIds)
        {
            if (!string.IsNullOrEmpty(p.ServerId) && !emittedServerIds.Add(p.ServerId!))
                return null;
            var item = new SyncItem
            {
                LocalId = p.Id,
                ServerId = p.ServerId,
                Type = p.Type.ToString(),
                Title = p.Title,
                BGColor = p.BGColor ?? p.GroupBGColor,
                Data = BuildItemData(p)
            };
            // 团队归属时附带团队 ID（服务端加密串，后端解析）
            if (p.OwnerType == "team" && !string.IsNullOrEmpty(p.TeamId))
                item.CorpId = p.TeamId;

            if (!isInsideGroup && p.Type == PanelType.Group && p.ChildPanels is { Count: > 0 })
            {
                item.Items = new List<SyncItem>();
                foreach (var child in p.ChildPanels)
                {
                    var childItem = BuildSyncItem(child, isInsideGroup: true, emittedServerIds);
                    if (childItem != null) item.Items.Add(childItem);
                }
            }
            return item;
        }

        /// <summary>模块内容参数：仅保留模块级设置，排除列表数据（列表数据通过行级端点同步）。</summary>
        private static JObject BuildItemData(PanelItem p)
        {
            var jo = JObject.FromObject(p);
            jo.Remove("Id");
            jo.Remove("ServerId");
            jo.Remove("Type");
            jo.Remove("Title");
            jo.Remove("BGColor");
            jo.Remove("GroupBGColor");
            jo.Remove("ChildPanels");
            // 排除列表数据（改由行级同步端点处理）
            jo.Remove("StickyNotes");
            jo.Remove("DeskNotes");
            jo.Remove("TodoItems");
            jo.Remove("TimerItems");
            jo.Remove("CountdownItems");
            jo.Remove("SignalLights");
            jo.Remove("ClipboardItems");
            jo.Remove("FileItems");
            jo.Remove("Pomodoro");
            jo.Remove("DashboardItems");
            jo.Remove("DigitalEmployeeIds");
            jo.Remove("FriendUserIds");
            jo.Remove("QuickItems");
            jo.Remove("CheckInItems");

            foreach (var prop in jo.Properties().Where(pr => pr.Value.Type == JTokenType.Null).ToList())
                prop.Remove();
            return jo;
        }

        /// <summary>
        /// 解析服务器响应中的 localId -> serverId 映射，同时写入两处：
        /// 1) <see cref="Settings.CloudIdMap"/>（settings.json 独立映射表）；
        /// 2) 对应 WindowConfig / PanelItem 的 ServerId 字段（windows.json 模型自身）。
        /// 响应格式：{ code: 200, data: { bars:[{localId,serverId}], items:[...], groups:[...] } }。
        /// 解析失败、code 非 200 或无 data 时静默跳过，不影响同步成功状态。
        /// </summary>
        private static void ApplyServerIdMappings(string responseJson, Settings settings, WindowConfigManager mgr)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(responseJson)) return;
                var root = JObject.Parse(responseJson);

                // 成功标志：code == 200
                if (root["code"]?.Value<int>() != 200) return;
                if (root["data"] is not JObject data) return;

                bool changed = false;

                // 映射 key 带账号作用域前缀：防止切换账号后 A 的 serverId 泄漏给 B（实际寻址走模型 ServerId 字段）
                var scopePrefix = LocalDbService.CurrentScope() + ":";

                // bars -> WindowConfig.ServerId
                if (data["bars"] is JArray barArr)
                {
                    foreach (var entry in barArr.OfType<JObject>())
                    {
                        string? localId = entry["localId"]?.ToString();
                        string? serverId = entry["serverId"]?.ToString();
                        if (string.IsNullOrEmpty(localId) || string.IsNullOrEmpty(serverId)) continue;
                        settings.CloudIdMap[scopePrefix + localId!] = serverId!;
                        var win = mgr.GetById(localId!);
                        if (win != null) win.ServerId = serverId;
                        changed = true;
                    }
                }

                // items / groups -> PanelItem.ServerId（group 本质也是 PanelItem）
                foreach (var section in new[] { "items", "groups" })
                {
                    if (data[section] is not JArray arr) continue;
                    foreach (var entry in arr.OfType<JObject>())
                    {
                        string? localId = entry["localId"]?.ToString();
                        string? serverId = entry["serverId"]?.ToString();
                        if (string.IsNullOrEmpty(localId) || string.IsNullOrEmpty(serverId)) continue;
                        settings.CloudIdMap[scopePrefix + localId!] = serverId!;
                        var item = FindPanelItem(mgr, localId!);
                        if (item != null) item.ServerId = serverId;
                        changed = true;
                    }
                }

                if (changed)
                {
                    settings.Save();
                    mgr.Save();
                    // 遗留 xid- 密文经服务端认领收敛后，同窗口内多个重复面板会被映射到同一 ServerId，
                    // 此处一次性去重（仅在真正移除过重复面板时写完成标记）
                    mgr.DedupPanelsSharingServerIdOnce();
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[CloudSync] failed to parse server ID mapping: {ex.Message}");
            }
        }

        /// <summary>按 localId 在所有窗口的模块（含 group 子项）中查找 PanelItem。</summary>
        private static PanelItem? FindPanelItem(WindowConfigManager mgr, string localId)
        {
            foreach (var win in mgr.Windows.ToList()) // 快照：同上
            {
                foreach (var p in win.Panels)
                {
                    if (p.Id == localId) return p;
                    if (p.ChildPanels != null)
                    {
                        foreach (var c in p.ChildPanels)
                            if (c.Id == localId) return c;
                    }
                }
            }
            return null;
        }

        #endregion
}
