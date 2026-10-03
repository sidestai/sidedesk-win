// ============================================================================
// App.DashboardWs.cs — Chrome 扩展数据看板桥接（自 App.BackendWs.cs 拆出）
// 拆出原因：ADR-0011 要求巨类「只减不增」。这批处理（getBrowsers / getTeams /
// addDashboardItem）直接落进 App.BackendWs.cs 后把它从 609 行撑到 947 行，dev 门禁
// （check-ui-decoupling 的巨类冻结）因此转红 —— 新功能应当先拆再加。
// 约定：数据看板 / 浏览器扩展相关的后端 WS 处理一律落本文件。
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
        /// Chrome 扩展数据看板桥接的消息分发。原来这三个分支**内联在 App.BackendWs.cs 的 WS 总入口里**，
        /// 拆出后由总入口调用 —— "命中即返回"的语义与拆分前一致（未命中时返回 false，让总入口继续往下走）。
        /// </summary>
        private bool TryHandleDashboardMessage(string? msgType, Guid clientId, Newtonsoft.Json.Linq.JObject obj)
        {
            switch (msgType)
            {
                case "getBrowsers": HandleGetBrowsers(clientId); return true;
                case "addDashboardItem": HandleAddDashboardItem(clientId, obj); return true;
                case "getTeams": HandleGetTeams(clientId); return true;
                case "getTasks":
                    // 扩展（重）连接后主动索取数据任务清单
                    Composition.AppContainer.Resolve<DataPollingService>().PushTasksToExtensions();
                    return true;
                case "showTabResult":
                    // 点击数据项时请扩展把匹配标签页切到前台的应答
                    Composition.AppContainer.Resolve<DataPollingService>().HandleExtensionShowTabResult(
                        (string?)obj["requestId"] ?? "", (bool?)obj["success"] ?? false);
                    return true;
                default: return false;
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
                await Composition.AppContainer.Resolve<Services.WebSocketServerService>().SendAsync(clientId, response);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] HandleGetBrowsers error: {ex.Message}");
                var errResponse = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "browsersList",
                    browsers = new List<object>()
                });
                await Composition.AppContainer.Resolve<Services.WebSocketServerService>().SendAsync(clientId, errResponse);
            }
        }

        /// <summary>处理获取团队列表请求：返回当前账号的团队（供扩展「所属团队/个人」下拉）</summary>
        private async void HandleGetTeams(Guid clientId)
        {
            try
            {
                var teams = await Composition.AppContainer.Resolve<Services.TeamService>().ListTeamsAsync();
                var list = (teams ?? new List<Team>())
                    .Select(t => new { id = t.Id, name = t.Name })
                    .Cast<object>()
                    .ToList();
                var response = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "teamsList",
                    teams = list
                });
                await Composition.AppContainer.Resolve<Services.WebSocketServerService>().SendAsync(clientId, response);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] HandleGetTeams error: {ex.Message}");
                var errResponse = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    type = "teamsList",
                    teams = new List<object>()
                });
                await Composition.AppContainer.Resolve<Services.WebSocketServerService>().SendAsync(clientId, errResponse);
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
                        try { available = await Composition.AppContainer.Resolve<Services.DataVariableService>().CheckAsync(s.VarKey, teamId); }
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
                    if (Composition.AppContainer.Resolve<Services.DataPollingService>().IsDuplicateSource(probe))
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
                Composition.AppContainer.Resolve<Services.DataPollingService>().SyncFromConfigs(WindowConfigs);
                // 面板重建须在 UI 线程执行（不等它 —— 这里只投递，返回值无意义）
                _ = Dispatcher.BeginInvoke(new Action(() =>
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
            await Composition.AppContainer.Resolve<Services.WebSocketServerService>().SendAsync(clientId, response);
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
