using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>窗口列表的一行数据（本地或团队），供页面 VM 渲染</summary>
public sealed record WindowRowData(
    string Index,
    string Name,
    string TypeText,
    string ModuleText,
    string? LocalId,
    string? ServerId,
    string OwnerType,
    bool ShowInTabs,
    bool ToggleEnabled)
{
    /// <summary>本地窗口（可编辑结构 / 可分享 / 可删除）</summary>
    public bool IsLocal => !string.IsNullOrEmpty(LocalId);
}

/// <summary>「我的分享」的一行数据（服务端返回字段的原样快照，显示文案由 VM 组装）</summary>
public sealed record ShareRowData(
    string ShareId,
    string Title,
    string Level,
    string Mode,
    string Code,
    string MaxUsesText,
    string UsedText,
    string Views,
    string ImporterCount,
    string Created,
    bool IsCopyMode);

/// <summary>分享导入的结果</summary>
public sealed record ShareImportResult(bool Ok, string Message, bool Added);

/// <summary>
/// 微屏窗口页的宿主能力（默认实现走 App / WindowConfigManager / 云同步与 HTTP；单测注入替身）。
/// <para>
/// 整改前这些调用直接写在 <c>SettingsWindow.xaml.cs</c> 的 <c>#region 微屏窗口管理</c> 里：
/// 窗口列表靠命令式建行 UI、显隐切换要同步两侧 dock、删除要补空 bar 并刷新所有主窗口、
/// 导入走 <c>/api/sidebar/share/import</c> 并按 copy/reference 走两条后续路径、我的分享列表与取消分享各一次 HTTP。
/// </para>
/// </summary>
public interface IWindowsSeam
{
    // ---------- 列表 ----------

    /// <summary>本地窗口行（含序号、类型文案、卡片数）</summary>
    List<WindowRowData> LoadLocalRows();

    /// <summary>团队窗口行（未登录或请求失败返回空表）</summary>
    Task<List<WindowRowData>> LoadTeamRowsAsync();

    /// <summary>是否有登录 Token（我的分享 / 团队窗口的前置）</summary>
    bool HasAccountToken { get; }

    // ---------- 行操作 ----------

    /// <summary>切换某本地窗口是否显示在顶部标签栏（同步两侧 dock 并刷新所有主窗口）</summary>
    void SetShowInTabs(string localId, bool show);

    /// <summary>删除窗口（本地移除 + 补空 bar + 刷新主窗口 + 后端删除）</summary>
    void DeleteWindow(string? localId, string? serverId);

    /// <summary>窗口名（结构编辑器标题用），不存在返回 null</summary>
    string? GetWindowName(string localId);

    /// <summary>是否已登录（分享入口的前置检查）</summary>
    bool IsLoggedIn { get; }

    // ---------- 导入 ----------

    /// <summary>用分享短码/链接导入微屏（内部完成建窗口、dock 挂载与 copy/reference 两条后续路径）</summary>
    Task<ShareImportResult> ImportShareAsync(string input);

    /// <summary>刷新所有主窗口（导入后的界面同步）</summary>
    void RefreshAllMainWindows();

    // ---------- 我的分享 ----------

    /// <summary>拉取我的分享列表（失败返回错误消息，由调用方决定提示）</summary>
    Task<(List<ShareRowData>? Rows, string? Error)> LoadMySharesAsync();

    /// <summary>取消一条分享</summary>
    Task<(bool Ok, string Msg)> CancelShareAsync(string shareId);

    // ---------- 结构编辑器 ----------

    /// <summary>深拷贝某窗口的面板结构（编辑在副本上进行，保存才写回）</summary>
    List<PanelItem> ClonePanels(string localId);

    /// <summary>把编辑后的面板结构写回窗口并刷新主窗口</summary>
    void SavePanels(string localId, List<PanelItem> panels);

    /// <summary>窗口是否已同步到服务端（有 ServerId，卡片级分享的前置）</summary>
    bool CanShareBar(string localId);

    /// <summary>服务端 bar id（卡片级分享用）</summary>
    string? GetBarServerId(string localId);

    /// <summary>面板类型 → 本地化显示名（宿主保留的实现，经此暴露给 VM）</summary>
    string PanelTypeName(PanelType type);

    /// <summary>面板显示名（优先自定义标题，其次类型名；插件卡片解析插件名）</summary>
    string PanelDisplayName(PanelItem panel);
}

/// <summary>seam 的真实实现：App / WindowConfigManager / CloudSyncService / HTTP 直通。</summary>
internal sealed class WindowsSeam : IWindowsSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static WindowConfigManager? Manager => Host?.WindowConfigs;

    public List<WindowRowData> LoadLocalRows()
    {
        var rows = new List<WindowRowData>();
        var mgr = Manager;
        if (mgr == null) return rows;

        for (int i = 0; i < mgr.Windows.Count; i++)
        {
            var win = mgr.Windows[i];
            rows.Add(new WindowRowData(
                Index: (i + 1).ToString(),
                Name: win.Name,
                TypeText: win.Type == WindowType.WebView ? Lang.T("common.web") : Lang.T("common.native"),
                ModuleText: (win.Panels?.Count ?? 0).ToString(),
                LocalId: win.Id,
                ServerId: win.ServerId,
                OwnerType: win.OwnerType,
                ShowInTabs: win.ShowInTabs,
                ToggleEnabled: true));
        }
        return rows;
    }

    public async Task<List<WindowRowData>> LoadTeamRowsAsync()
    {
        var rows = new List<WindowRowData>();
        var app = Host;
        var token = app?.AppSettings.AccountToken;
        if (string.IsNullOrEmpty(token)) return rows;

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var req = new System.Net.Http.HttpRequestMessage(
                System.Net.Http.HttpMethod.Get, Constants.URLs.ServerBaseUrl + "/api/sidebar/bar/visible");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var resp = await Services.HttpLog.SendAsync(http, req);
            string json = await resp.Content.ReadAsStringAsync();
            var root = Newtonsoft.Json.Linq.JObject.Parse(json);

            if (root["code"]?.ToObject<int>() == 200 && root["data"] is Newtonsoft.Json.Linq.JArray bars)
            {
                var teamBars = bars.Where(b => b["ownerType"]?.ToString() == "team").ToList();
                for (int ti = 0; ti < teamBars.Count; ti++)
                {
                    var bar = teamBars[ti];
                    bool canEdit = bar["canEdit"]?.ToObject<bool>() ?? false;
                    rows.Add(new WindowRowData(
                        Index: (ti + 1).ToString(),
                        Name: bar["title"]?.ToString() ?? Lang.T("digitalEmployee.untitled"),
                        TypeText: canEdit ? Lang.T("settings.editable") : Lang.T("common.readOnly"),
                        ModuleText: "-",
                        LocalId: null,
                        ServerId: bar["barServerId"]?.ToString(),
                        OwnerType: "team",
                        ShowInTabs: false,
                        ToggleEnabled: false));
                }
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug($"[Settings] failed to pull window list: {ex.Message}");
        }
        return rows;
    }

    public bool HasAccountToken => !string.IsNullOrEmpty(Host?.AppSettings.AccountToken);

    public void SetShowInTabs(string localId, bool show)
    {
        var app = Host;
        var mgr = Manager;
        if (app == null || mgr == null) return;

        var config = mgr.GetById(localId);
        if (config == null) return;

        config.ShowInTabs = show;
        if (show)
        {
            // 按 Windows 列表中的顺序插回两侧 dock 的 WindowIds
            int orderIndex = mgr.Windows.IndexOf(config);
            InsertIntoDock(mgr, mgr.LeftDock, config.Id, orderIndex);
            InsertIntoDock(mgr, mgr.RightDock, config.Id, orderIndex);
        }
        else
        {
            mgr.LeftDock.WindowIds.Remove(config.Id);
            mgr.RightDock.WindowIds.Remove(config.Id);
        }

        mgr.Save();
        ApplyWindowStructureChange();
    }

    public void DeleteWindow(string? localId, string? serverId)
    {
        var app = Host;
        var mgr = Manager;
        if (app == null || mgr == null || string.IsNullOrEmpty(localId)) return;

        mgr.Remove(localId);
        // 删光所有 bar 后立即补一个空 bar，避免侧边栏空白且右键失效的死状态
        mgr.EnsureAtLeastOneBar();
        ApplyWindowStructureChange();
        if (!string.IsNullOrEmpty(serverId))
            _ = Composition.AppContainer.Resolve<Services.CloudSyncService>().DeleteBarOnServerAsync(serverId);
    }

    public string? GetWindowName(string localId) => Manager?.GetById(localId)?.Name;

    public bool IsLoggedIn => HasAccountToken;

    public async Task<ShareImportResult> ImportShareAsync(string input)
    {
        var app = Host;
        if (app == null) return new ShareImportResult(false, Lang.T("settings.importFailed"), false);

        // 从 URL 提取短码
        string code = input;
        if (input.Contains("/s/"))
        {
            var parts = input.Split("/s/");
            if (parts.Length > 1) code = parts[1].Trim().TrimEnd('/');
        }

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            // 预生成本地窗口 GUID 随导入请求上报，服务器记录在 share_import.local_id（供取消分享/失效清理按窗口匹配）
            string importLocalId = Guid.NewGuid().ToString();
            var payload = Newtonsoft.Json.JsonConvert.SerializeObject(new { shareCode = code, localId = importLocalId });
            using var content = new System.Net.Http.StringContent(payload, System.Text.Encoding.UTF8, "application/json");
            using var req = new System.Net.Http.HttpRequestMessage(
                System.Net.Http.HttpMethod.Post, Constants.URLs.ServerBaseUrl + "/api/sidebar/share/import") { Content = content };
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + app.AppSettings.AccountToken);
            using var resp = await Services.HttpLog.SendAsync(http, req);
            string json = await resp.Content.ReadAsStringAsync();
            var root = Newtonsoft.Json.Linq.JObject.Parse(json);

            if (root["code"]?.ToObject<int>() != 200)
                return new ShareImportResult(false, root["msg"]?.ToString() ?? Lang.T("settings.importFailed"), false);

            var dataNode = root["data"];
            string? shareMode = dataNode?["shareMode"]?.ToString();
            var newWin = new WindowConfig
            {
                Id = importLocalId,
                Name = Lang.T("common.importWindow"),
                ServerId = dataNode?["barServerId"]?.ToString(),
                ShareMode = shareMode,
                SourceBarId = dataNode?["sourceBarId"]?.ToString(),
                ShareId = dataNode?["shareId"]?.ToString(),
                ShareCode = dataNode?["shareCode"]?.ToString(),
                AllowEdit = dataNode?["allowEdit"]?.ToObject<bool>() ?? true,
                AllowDelete = dataNode?["allowDelete"]?.ToObject<bool>() ?? true,
                AllowReShare = dataNode?["allowReShare"]?.ToObject<bool>() ?? false,
                OwnerType = "personal",
            };
            app.WindowConfigs.AddToAllDocks(newWin);
            // 新微屏同步进入两侧 dock，广播刷新所有窗口的顶部标签
            app.RefreshAllWindowTabs();

            if (shareMode == "reference")
            {
                // 引用整窗口：服务端已把源窗口每个模块展开成 item 级引用记录，并在 data.items 返回模块明细。
                // 客户端据此建 panels（绑源 itemId）+ 逐个全量拉行，内容与源窗口实时共享；
                // 行可见性/实时通知/失效清理均由服务端 item 级记录自动接管（逻辑集中在 CloudSyncService）。
                var refItems = dataNode?["items"] as Newtonsoft.Json.Linq.JArray;
                if (refItems != null && refItems.Count > 0)
                {
                    await Composition.AppContainer.Resolve<Services.CloudSyncService>().BuildReferenceWindowPanelsAsync(
                        newWin, refItems, shareMode!,
                        dataNode?["shareId"]?.ToString(), dataNode?["shareCode"]?.ToString(),
                        newWin.AllowEdit, newWin.AllowDelete, newWin.AllowReShare);
                    app.WindowConfigs.Save();
                }
                app.RefreshAllMainWindows();
            }
            else
            {
                // copy 模式：服务端已把源窗口全部模块复制到新窗口(barServerId)，但本地 newWin.Panels 为空。
                // SyncNowAsync 只同步行数据不拉结构，必须用 ReconcileAsync(pushLocal:false) 拉服务端结构把模块补进来，否则窗口空着要等重启。
                await Composition.AppContainer.Resolve<Services.CloudSyncService>().ReconcileAsync(pushLocal: false);
            }

            string modeText = shareMode == "copy" ? Lang.T("common.copy") : Lang.T("common.reference");
            return new ShareImportResult(true, Lang.TF("settings.importWindowAddedMessage", modeText), true);
        }
        catch (Exception ex)
        {
            return new ShareImportResult(false, Lang.TF("settings.importFailedDetail", ex.Message), false);
        }
    }

    public void RefreshAllMainWindows() => Host?.RefreshAllMainWindows();

    public async Task<(List<ShareRowData>? Rows, string? Error)> LoadMySharesAsync()
    {
        var app = Host;
        var token = app?.AppSettings.AccountToken;
        if (string.IsNullOrEmpty(token)) return (null, Lang.T("common.pleaseLogInFirst"));

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var req = new System.Net.Http.HttpRequestMessage(
                System.Net.Http.HttpMethod.Get, Constants.URLs.ServerBaseUrl + "/api/sidebar/share/list/mine");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var resp = await Services.HttpLog.SendAsync(http, req);
            string json = await resp.Content.ReadAsStringAsync();
            var root = Newtonsoft.Json.Linq.JObject.Parse(json);

            if (root["code"]?.ToObject<int>() != 200 || root["data"] is not Newtonsoft.Json.Linq.JArray shares)
                return (null, root["msg"]?.ToString() ?? Lang.T("settings.fetchShareListFailed"));

            var rows = new List<ShareRowData>();
            foreach (var s in shares)
            {
                bool isItem = s["shareLevel"]?.ToString() == "item";
                string itemTitle = s["itemTitle"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(itemTitle))
                {
                    itemTitle = s["itemType"]?.ToString() switch
                    {
                        "QuickGroup" => Lang.T("common.shortcut"),
                        "StickyNotes" => Lang.T("common.stickyNotes"),
                        _ => Lang.T("settings.untitledModule"),
                    };
                }
                string created = s["createdAt"]?.ToString() ?? "";
                if (DateTime.TryParse(created, out var dt)) created = dt.ToString("yyyy-MM-dd HH:mm");
                int maxUses = s["maxUses"]?.ToObject<int>() ?? 0;

                rows.Add(new ShareRowData(
                    ShareId: s["shareId"]?.ToString() ?? "",
                    Title: isItem ? itemTitle : (s["barTitle"]?.ToString() ?? Lang.T("settings.untitledWindow")),
                    Level: isItem ? Lang.T("common.module") : Lang.T("common.window"),
                    Mode: s["shareMode"]?.ToString() == "copy" ? Lang.T("common.copy") : Lang.T("common.reference"),
                    Code: s["shareCode"]?.ToString() ?? "",
                    MaxUsesText: maxUses == 0 ? "∞" : maxUses.ToString(),
                    UsedText: s["usedCount"]?.ToString() ?? "0",
                    Views: s["viewCount"]?.ToString() ?? "0",
                    ImporterCount: s["importerCount"]?.ToString() ?? "0",
                    Created: created,
                    IsCopyMode: s["shareMode"]?.ToString() == "copy"));
            }
            return (rows, null);
        }
        catch (Exception ex)
        {
            return (null, Lang.TF("settings.fetchShareListFailedDetail", ex.Message));
        }
    }

    public async Task<(bool Ok, string Msg)> CancelShareAsync(string shareId)
    {
        var app = Host;
        var token = app?.AppSettings.AccountToken;
        if (string.IsNullOrEmpty(token)) return (false, Lang.T("common.pleaseLogInFirst"));

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var req = new System.Net.Http.HttpRequestMessage(
                System.Net.Http.HttpMethod.Delete, $"{Constants.URLs.ServerBaseUrl}/api/sidebar/share/{shareId}");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using var resp = await Services.HttpLog.SendAsync(http, req);
            string json = await resp.Content.ReadAsStringAsync();
            var root = Newtonsoft.Json.Linq.JObject.Parse(json);
            return root["code"]?.ToObject<int>() == 200
                ? (true, "")
                : (false, root["msg"]?.ToString() ?? Lang.T("settings.cancelShareFailed"));
        }
        catch (Exception ex)
        {
            return (false, Lang.TF("settings.cancelShareFailedDetail", ex.Message));
        }
    }

    public List<PanelItem> ClonePanels(string localId)
    {
        var win = Manager?.GetById(localId);
        if (win == null) return new List<PanelItem>();
        // 通过 JSON 深拷贝：所有编辑都在副本上进行，点「保存」才写回（点「取消」则丢弃）
        return Newtonsoft.Json.JsonConvert.DeserializeObject<List<PanelItem>>(
            Newtonsoft.Json.JsonConvert.SerializeObject(win.Panels)) ?? new List<PanelItem>();
    }

    public void SavePanels(string localId, List<PanelItem> panels)
    {
        var app = Host;
        var win = Manager?.GetById(localId);
        if (app == null || win == null) return;
        win.Panels = panels;
        app.WindowConfigs.Save();
        app.RefreshAllNativePanels();
    }

    public bool CanShareBar(string localId) => !string.IsNullOrEmpty(Manager?.GetById(localId)?.ServerId);

    public string? GetBarServerId(string localId) => Manager?.GetById(localId)?.ServerId;

    public string PanelTypeName(PanelType type) => SideDesk.SettingsWindow.GetPanelTypeName(type);

    public string PanelDisplayName(PanelItem panel)
    {
        if (panel.Type == PanelType.QuickGroup)
        {
            // 快捷方式：分组名已为面板自有属性（原 quickgroups.json 数据已迁入）
            string groupName = string.IsNullOrEmpty(panel.QuickGroupName) ? Lang.T("common.shortcut") : panel.QuickGroupName;
            return string.IsNullOrEmpty(panel.Title) ? groupName : panel.Title;
        }

        if (panel.Type == PanelType.Plugin)
        {
            string pluginName = Lang.T("common.plugins");
            if (!string.IsNullOrEmpty(panel.PluginId))
            {
                var p = Composition.AppContainer.Resolve<Services.Plugins.PluginLoaderService>().GetPlugin(panel.PluginId);
                if (p != null) pluginName = p.Config.DisplayName;
            }
            return string.IsNullOrEmpty(panel.Title) ? pluginName : panel.Title;
        }

        return string.IsNullOrEmpty(panel.Title) ? PanelTypeName(panel.Type) : panel.Title;
    }

    /// <summary>按全局顺序将窗口 Id 插入 dock 的 WindowIds（保持与 Windows 列表一致的相对顺序）</summary>
    private static void InsertIntoDock(WindowConfigManager mgr, DockWindowState dock, string windowId, int orderIndex)
    {
        if (dock.WindowIds.Contains(windowId)) return;
        int insertAt = 0;
        for (int i = 0; i < orderIndex && i < mgr.Windows.Count; i++)
        {
            var prevId = mgr.Windows[i].Id;
            int pos = dock.WindowIds.IndexOf(prevId);
            if (pos >= 0) insertAt = pos + 1;
        }
        dock.WindowIds.Insert(Math.Min(insertAt, dock.WindowIds.Count), windowId);
    }

    /// <summary>微屏结构变更（删除 / 显隐切换）后统一兜底：刷新所有主窗口标签并修正活动索引，避免停留在已删除/已隐藏的微屏</summary>
    private static void ApplyWindowStructureChange()
    {
        var app = Host;
        if (app == null) return;
        app.RefreshAllWindowTabs();
        foreach (System.Windows.Window w in System.Windows.Application.Current.Windows)
        {
            if (w is not SideDesk.MainWindow mw || !mw.IsLoaded) continue;
            var dock = mw.DockState;
            if (dock == null) continue;
            if (dock.ActiveIndex >= dock.WindowIds.Count)
                dock.ActiveIndex = Math.Max(0, dock.WindowIds.Count - 1);
            if (dock.WindowIds.Count > 0)
                mw.SwitchToWindowByIndex(dock.ActiveIndex);
            else
                mw.sidebarPanel.ClearContent();
        }
    }
}
