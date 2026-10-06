using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>概述页六张卡片的摘要数据（都是本地可算的现成值，除每日活跃来自本地缓存）</summary>
public sealed record MyDataSummary(
    int StickyCount,
    DateTime? StickyLatest,
    int ClipboardCount,
    DateTime? ClipboardLatest,
    bool LoggedIn,
    double? PomodoroToday,
    int LocalVarCount,
    int VariableSetCount,
    int BackgroundVarCount,
    int TodoPending,
    int TodoDone,
    string ScreenTimeText);

/// <summary>归属查询上下文：团队名表（加密团队 ID → 名称）+ 卡片创作者表（卡片 ServerId → 归属信息）</summary>
public sealed class OwnershipContext
{
    /// <summary>团队名表（未登录 / 后端不可达时为 null，调用方降级显示）</summary>
    public Dictionary<string, string>? Teams { get; set; }

    /// <summary>卡片创作者表（同上）</summary>
    public Dictionary<string, ItemOwnerInfo>? Creators { get; set; }
}

/// <summary>便签详情的一行（含删除与打开编辑器所需的面板引用）</summary>
public sealed record StickyRowData(PanelItem Panel, StickyNote Note, string Location);

/// <summary>剪贴板详情的一行</summary>
public sealed record ClipboardRowData(PanelItem Panel, ClipboardSavedItem Item, string Location);

/// <summary>待办详情的一行</summary>
public sealed record TodoRowData(PanelItem Panel, TodoItem Todo, string Location);

/// <summary>数据变量详情的一行（面板数据项或后台数据项；后台项的 Panel 为 null）</summary>
public sealed record VariableRowData(PanelItem? Panel, DataDashboardItem Item, string Location);

/// <summary>屏幕时长一行（时间桶 + 应用明细）</summary>
public sealed record ScreenTimeRowData(
    string Period,
    TimeSpan Total,
    IReadOnlyList<(string Process, TimeSpan Duration)> Apps);

/// <summary>看板数据项的一行（同一数据源的多个出处已合并）</summary>
public sealed record DashboardItemRowData(DataDashboardItem Item, string Source);

/// <summary>
/// 「我的数据」页与其详情窗口（含「我的数据看板」独立窗口）的宿主能力。
/// <para>
/// 整改前这些读取与变更散在 <c>SettingsWindow.MyData.cs</c>（1257 行）、
/// <c>SettingsWindow.MyData.Sticky.cs</c>（173 行）与 <c>SettingsWindow.xaml.cs</c> 的
/// 「我的数据看板」区（约 600 行）里，全部命令式建 UI，零测试覆盖。
/// 现在数据与变更集中在本 seam（默认实现走 App / 各服务单例；单测注入替身），
/// 呈现与命令在各 VM 内。
/// </para>
/// </summary>
public interface IMyDataSeam
{
    // ---------- 概述 ----------

    /// <summary>汇总六张卡片的摘要</summary>
    MyDataSummary CollectSummary();

    // ---------- 归属信息 ----------

    /// <summary>加载归属上下文（团队名 + 卡片创作者）；未登录时对应表为 null</summary>
    Task<OwnershipContext> LoadOwnershipAsync(IEnumerable<string?> serverIds);

    /// <summary>卡片归属完整描述：团队「名」/ 个人 · 共享卡片(复制/引用) · 创作者 XX</summary>
    string OwnershipText(PanelItem panel, OwnershipContext ctx);

    /// <summary>共享卡片标识 + 创作者（不含团队/个人归属）</summary>
    string ShareCreatorText(PanelItem panel, OwnershipContext ctx);

    /// <summary>面板所在位置（窗口名 + 面板名/类型）</summary>
    string PanelLocation(WindowConfig window, PanelItem panel);

    /// <summary>时长格式化（时/分/秒）</summary>
    string FormatDuration(TimeSpan ts);

    /// <summary>数值格式化（整数不带小数）</summary>
    string FormatNum(double v);

    // ---------- 便签详情 ----------

    /// <summary>全部面板的便签（含所在位置）</summary>
    List<StickyRowData> LoadStickyRows();

    /// <summary>删除一条便签并落盘</summary>
    void DeleteSticky(StickyRowData row);

    /// <summary>便签编辑后回写时间戳并落盘</summary>
    void TouchSticky(StickyNote note);

    /// <summary>关键词是否命中便签（null 表示无关键词，全部命中）</summary>
    bool StickyMatches(StickyNote note, string? keyword);

    /// <summary>便签预览文本（供搜索命中片段判断）</summary>
    string StickyPreview(StickyNote note);

    // ---------- 剪贴板 / 每日活跃 / 待办 ----------

    /// <summary>全部面板的剪贴板收藏</summary>
    List<ClipboardRowData> LoadClipboardRows();

    /// <summary>每日活跃的行（未登录返回 null；后端不可达返回空表）</summary>
    Task<List<(string Scope, string Type, double Today, double Week, double Month)>?> LoadDailyActivityRowsAsync();

    /// <summary>全部面板的待办</summary>
    List<TodoRowData> LoadTodoRows();

    // ---------- 数据变量 ----------

    /// <summary>本地变量定义（面板数据项 + 后台数据项，按变量名去重）</summary>
    List<VariableRowData> LoadVariableRows();

    /// <summary>本地变量集</summary>
    List<VariableSet> LoadVariableSets();

    /// <summary>变量集当前值（无值返回 null）</summary>
    string? VariableSetValue(VariableSet set);

    /// <summary>变量集聚合逻辑的本地化名</summary>
    string VariableSetOpName(string op);

    /// <summary>云端登记的变量集（其他设备 / 团队成员创建）</summary>
    List<(VariableSet Set, string? Value)> RemoteVariableSets();

    /// <summary>拉取云端变量集（个人 + 已加入团队）</summary>
    Task PullRemoteVariableSetsAsync();

    /// <summary>删除云端变量集登记</summary>
    Task<bool> DeleteRemoteVariableSetAsync(VariableSet set);

    /// <summary>删除本地变量集并重建服务</summary>
    void DeleteLocalVariableSet(VariableSet set);

    /// <summary>新增本地变量集并重建服务</summary>
    void AddLocalVariableSet(VariableSet set);

    /// <summary>变量名在本地是否重复（跨所有面板与后台项，同作用域内）</summary>
    bool IsVarKeyDuplicateLocally(string varKey, string? teamId, string? excludeItemId);

    /// <summary>后端权威校验变量名是否可用</summary>
    Task<bool> CheckVarKeyAsync(string varKey, string? teamId);

    /// <summary>候选变量名（本地变量定义 + 运行中的轮询项，按名去重）</summary>
    List<string> VariableCandidates();

    /// <summary>变量名 → 运行中的值列表（同名变量多 Profile/账号下的值都参与聚合）</summary>
    Dictionary<string, List<string>> RunningVariableValues();

    /// <summary>按聚合逻辑与来源解析出的匹配变量名</summary>
    List<string> ResolveSourceKeys(VariableSet set, List<string> candidates);

    /// <summary>算聚合值（预览用）</summary>
    string ComputeValue(VariableSet set, Dictionary<string, List<string>> running);

    /// <summary>把逗号分隔的变量集来源拆成条目</summary>
    List<string> SplitPatterns(string text);

    // ---------- 屏幕时长 ----------

    /// <summary>按粒度查询屏幕时长（本地 + 云端其他设备合并）</summary>
    Task<List<ScreenTimeRowData>> LoadScreenTimeAsync(string granularity, DateTime? from, DateTime? to);

    // ---------- 我的数据看板（独立窗口） ----------

    /// <summary>看板数据项（面板数据项 + 后台数据项，同一数据源合并出处）</summary>
    List<DashboardItemRowData> LoadDashboardItems();

    /// <summary>数据项的连接状态（连接中 / 已连接 / 出错 / 空闲）</summary>
    string DashboardItemState(DataDashboardItem item);

    /// <summary>数据项是否有可断开的连接</summary>
    bool HasDashboardConnection(DataDashboardItem item);

    /// <summary>断开该数据项的连接</summary>
    void DisconnectDashboardItem(DataDashboardItem item);

    /// <summary>立即刷新该数据项</summary>
    Task RefreshDashboardItemAsync(DataDashboardItem item);

    /// <summary>添加后台数据项（已完成全部校验）</summary>
    void AddBackgroundDashboardItem(DataDashboardItem item);

    /// <summary>同一数据源是否已存在（同模板 / 同网址+选择器+提取，且同浏览器与 Profile）</summary>
    bool IsDuplicateDashboardSource(DataDashboardItem item);

    /// <summary>可选数据模板（供「添加后台数据项」下拉）</summary>
    List<DataTemplate> LoadTemplates();

    /// <summary>已登记浏览器（含 Profile，供「添加后台数据项」下拉）</summary>
    List<BrowserOption> LoadBrowsers();

    /// <summary>团队列表（失败返回 null）</summary>
    Task<List<Team>?> LoadTeamsAsync();
}

/// <summary>浏览器下拉选项（含 Profile 列表）</summary>
public sealed record BrowserOption(string Id, string Name, IReadOnlyList<(string Id, string Name)> Profiles);

/// <summary>seam 的真实实现：App 配置 + 各服务单例直通。</summary>
internal sealed class MyDataSeam : IMyDataSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static WindowConfigManager Manager => Host!.WindowConfigs;

    /// <summary>团队名缓存（加密团队 ID → 团队名），设置窗口生命周期内只拉一次</summary>
    private Dictionary<string, string>? _teamNameCache;

    public MyDataSummary CollectSummary()
    {
        int stickyCount = 0;
        DateTime? stickyLatest = null;
        int clipCount = 0;
        DateTime? clipLatest = null;
        int todoPending = 0, todoDone = 0;

        WalkPanels((w, p) =>
        {
            if (p.StickyNotes != null)
            {
                stickyCount += p.StickyNotes.Count;
                foreach (var n in p.StickyNotes)
                    if (stickyLatest == null || n.UpdatedAt > stickyLatest) stickyLatest = n.UpdatedAt;
            }
            if (p.ClipboardItems != null)
            {
                clipCount += p.ClipboardItems.Count;
                foreach (var c in p.ClipboardItems)
                    if (clipLatest == null || c.SavedAt > clipLatest) clipLatest = c.SavedAt;
            }
            if (p.TodoItems != null)
            {
                todoPending += p.TodoItems.Count(t => !t.IsDone);
                todoDone += p.TodoItems.Count(t => t.IsDone);
            }
        });

        bool loggedIn = !string.IsNullOrEmpty(Host?.AppSettings.AccountToken);
        double? pomodoro = null;
        if (loggedIn)
            pomodoro = Composition.AppContainer.Resolve<DailyActivityService>().TryGetCachedValue(null, DailyActivityTypes.Pomodoro, DateTime.Today);

        int localVars = LoadVariableRows().Count;
        int sets = Manager.VariableSets.Count;
        int bgVars = Manager.BackgroundDashboardItems.Count(d => !string.IsNullOrEmpty(d.VarKey));

        string screenTime;
        try
        {
            var usage = SideDesk.Services.WindowUsageStats.GetAppUsageSummary();
            var total = usage.Aggregate(TimeSpan.Zero, (acc, i) => acc + i.TotalDuration);
            screenTime = usage.Count == 0
                ? Lang.T("settings.noUsageRecordsToday")
                : Lang.TF("settings.todayApps", FormatDuration(total), usage.Count);
        }
        catch
        {
            screenTime = Lang.T("settings.readUsageFailed");
        }

        return new MyDataSummary(stickyCount, stickyLatest, clipCount, clipLatest, loggedIn, pomodoro,
            localVars, sets, bgVars, todoPending, todoDone, screenTime);
    }

    public async Task<OwnershipContext> LoadOwnershipAsync(IEnumerable<string?> serverIds)
    {
        var ctx = new OwnershipContext { Teams = _teamNameCache };
        if (string.IsNullOrEmpty(Host?.AppSettings.AccountToken)) return ctx;

        var ids = serverIds.Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).Distinct().ToList();
        var teamTask = ctx.Teams == null ? Composition.AppContainer.Resolve<TeamService>().ListTeamsAsync() : Task.FromResult<List<Team>?>(null);
        var creatorTask = ids.Count > 0
            ? Composition.AppContainer.Resolve<TeamService>().GetItemCreatorsAsync(ids)
            : Task.FromResult<Dictionary<string, ItemOwnerInfo>?>(null);

        var teamList = await teamTask;
        if (ctx.Teams == null && teamList != null)
        {
            ctx.Teams = teamList.ToDictionary(t => t.Id, t => t.Name);
            _teamNameCache = ctx.Teams;
        }
        ctx.Creators = await creatorTask;
        return ctx;
    }

    public string OwnershipText(PanelItem panel, OwnershipContext ctx)
    {
        var parts = new List<string>();
        if (panel.OwnerType == "team")
        {
            string? teamName = panel.TeamName;
            if (string.IsNullOrEmpty(teamName) && !string.IsNullOrEmpty(panel.TeamId) && ctx.Teams != null)
                ctx.Teams.TryGetValue(panel.TeamId!, out teamName);
            // 本地无团队名快照时用服务端归属的团队名兜底
            if (string.IsNullOrEmpty(teamName) && !string.IsNullOrEmpty(panel.ServerId) && ctx.Creators != null
                && ctx.Creators.TryGetValue(panel.ServerId!, out var byCorp) && !string.IsNullOrEmpty(byCorp.CorpName))
                teamName = byCorp.CorpName;
            parts.Add(string.IsNullOrEmpty(teamName) ? Lang.T("common.team") : Lang.TF("settings.teamNamed", teamName));
        }
        else
        {
            parts.Add(Lang.T("common.personal"));
        }

        string extra = ShareCreatorText(panel, ctx);
        if (!string.IsNullOrEmpty(extra)) parts.Add(extra);
        return string.Join(" · ", parts);
    }

    public string ShareCreatorText(PanelItem panel, OwnershipContext ctx)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(panel.ShareMode))
            parts.Add(panel.ShareMode == "reference"
                ? Lang.T("settings.sharedComponentReference")
                : Lang.T("settings.sharedComponentCopy"));
        if (!string.IsNullOrEmpty(panel.ServerId) && ctx.Creators != null
            && ctx.Creators.TryGetValue(panel.ServerId!, out var info) && !string.IsNullOrEmpty(info.CreatorName))
            parts.Add(Lang.TF("settings.creator", info.CreatorName));
        return string.Join(" · ", parts);
    }

    public string PanelLocation(WindowConfig window, PanelItem panel)
        => Lang.TF("settings.windowSummary", window.Name,
            string.IsNullOrEmpty(panel.Title) ? panel.Type.ToString() : panel.Title);

    public string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalHours >= 1) return Lang.TF("settings.hMin", (int)ts.TotalHours, ts.Minutes);
        if (ts.TotalMinutes >= 1) return Lang.TF("settings.minutesValue", ts.Minutes);
        return Lang.TF("settings.secondsValue", (int)ts.TotalSeconds);
    }

    public string FormatNum(double v) => v == Math.Floor(v) ? v.ToString("0") : v.ToString("0.#");

    public List<StickyRowData> LoadStickyRows()
    {
        var rows = new List<StickyRowData>();
        WalkPanels((w, p) =>
        {
            if (p.StickyNotes == null) return;
            foreach (var n in p.StickyNotes) rows.Add(new StickyRowData(p, n, PanelLocation(w, p)));
        });
        return rows;
    }

    public void DeleteSticky(StickyRowData row)
    {
        row.Panel.StickyNotes?.RemoveAll(n => n.Id == row.Note.Id);
        Manager.Save();
    }

    public void TouchSticky(StickyNote note)
    {
        note.UpdatedAt = DateTime.Now;
        Manager.Save();
    }

    public bool StickyMatches(StickyNote note, string? keyword) => StickyNoteSearch.Matches(note, keyword);

    public string StickyPreview(StickyNote note) => note.Preview;

    public List<ClipboardRowData> LoadClipboardRows()
    {
        var rows = new List<ClipboardRowData>();
        WalkPanels((w, p) =>
        {
            if (p.ClipboardItems == null) return;
            foreach (var c in p.ClipboardItems) rows.Add(new ClipboardRowData(p, c, PanelLocation(w, p)));
        });
        return rows;
    }

    public async Task<List<(string Scope, string Type, double Today, double Week, double Month)>?> LoadDailyActivityRowsAsync()
    {
        if (string.IsNullOrEmpty(Host?.AppSettings.AccountToken)) return null;

        var types = await Composition.AppContainer.Resolve<DailyActivityService>().ListTypesAsync(null);
        if (types == null) return new List<(string, string, double, double, double)>();

        var rows = new List<(string Scope, string Type, double Today, double Week, double Month)>();
        var end = DateTime.Today;
        var start = end.AddDays(-29);

        async Task AddAsync(string scope, string type, string? corpId)
        {
            var values = await Composition.AppContainer.Resolve<DailyActivityService>().GetValuesAsync(corpId, type, start, end);
            double today = values != null && values.TryGetValue(end.ToString("yyyy-MM-dd"), out var v) ? v : 0;
            double week = 0, month = 0;
            if (values != null)
            {
                foreach (var kv in values)
                {
                    month += kv.Value;
                    if (DateTime.TryParse(kv.Key, out var d) && d >= end.AddDays(-6)) week += kv.Value;
                }
            }
            rows.Add((scope, type, today, week, month));
        }

        foreach (var t in types) await AddAsync(Lang.T("common.personal"), t, null);

        var teams = await Composition.AppContainer.Resolve<TeamService>().ListTeamsAsync();
        if (teams != null)
        {
            foreach (var team in teams)
            {
                var teamTypes = await Composition.AppContainer.Resolve<DailyActivityService>().ListTypesAsync(team.Id);
                if (teamTypes == null) continue;
                foreach (var t in teamTypes) await AddAsync(Lang.TF("settings.teamNamed", team.Name), t, team.Id);
            }
        }
        return rows;
    }

    public List<TodoRowData> LoadTodoRows()
    {
        var rows = new List<TodoRowData>();
        WalkPanels((w, p) =>
        {
            if (p.TodoItems == null) return;
            foreach (var t in p.TodoItems) rows.Add(new TodoRowData(p, t, PanelLocation(w, p)));
        });
        return rows;
    }

    public List<VariableRowData> LoadVariableRows()
    {
        var local = new Dictionary<string, VariableRowData>(StringComparer.OrdinalIgnoreCase);
        WalkPanels((w, p) =>
        {
            if (p.DashboardItems == null) return;
            foreach (var d in p.DashboardItems)
                if (!string.IsNullOrEmpty(d.VarKey) && string.IsNullOrEmpty(d.RefVarKey))
                    local.TryAdd(d.VarKey, new VariableRowData(p, d, PanelLocation(w, p)));
        });
        foreach (var d in Manager.BackgroundDashboardItems)
            if (!string.IsNullOrEmpty(d.VarKey))
                local.TryAdd(d.VarKey, new VariableRowData(null, d, Lang.T("settings.backgroundPolling")));
        return local.Values.ToList();
    }

    public List<VariableSet> LoadVariableSets() => Manager.VariableSets.ToList();

    public string? VariableSetValue(VariableSet set) => Composition.AppContainer.Resolve<VariableSetService>().FindItemByVarKey(set.VarKey)?.Value;

    public string VariableSetOpName(string op) => (op ?? "").ToUpperInvariant() switch
    {
        "AVG" => Lang.T("common.average"),
        "MAX" => Lang.T("common.max"),
        "MIN" => Lang.T("common.min"),
        "COUNT" => Lang.T("common.count"),
        _ => Lang.T("common.sum"),
    };

    public List<(VariableSet Set, string? Value)> RemoteVariableSets()
    {
        var localKeys = new HashSet<string>(Manager.VariableSets.Select(v => v.VarKey), StringComparer.OrdinalIgnoreCase);
        var list = new List<(VariableSet, string?)>();
        foreach (var r in Composition.AppContainer.Resolve<VariableSetService>().GetRemoteSets())
        {
            if (string.IsNullOrEmpty(r.VarKey) || localKeys.Contains(r.VarKey)) continue;
            list.Add((r, Composition.AppContainer.Resolve<VariableSetService>().FindItemByVarKey(r.VarKey)?.Value));
        }
        return list;
    }

    public Task PullRemoteVariableSetsAsync() => Composition.AppContainer.Resolve<VariableSetService>().PullRemoteAsync();

    public Task<bool> DeleteRemoteVariableSetAsync(VariableSet set)
        => Task.Run(() => Composition.AppContainer.Resolve<DataVariableService>().DeleteSetAsync(set.VarKey, set.TeamId));

    public void DeleteLocalVariableSet(VariableSet set)
    {
        Manager.VariableSets.Remove(set);
        Manager.Save();
        Composition.AppContainer.Resolve<VariableSetService>().Rebuild();
    }

    public void AddLocalVariableSet(VariableSet set)
    {
        Manager.VariableSets.Add(set);
        Manager.Save();
        Composition.AppContainer.Resolve<VariableSetService>().Rebuild();
    }

    public bool IsVarKeyDuplicateLocally(string varKey, string? teamId, string? excludeItemId)
    {
        bool SameScope(DataDashboardItem di)
        {
            if (di.Id == excludeItemId) return false;
            if (string.IsNullOrEmpty(di.VarKey)) return false;
            if (!string.Equals(di.VarKey, varKey, StringComparison.OrdinalIgnoreCase)) return false;
            bool diPersonal = string.IsNullOrEmpty(di.TeamId);
            bool targetPersonal = string.IsNullOrEmpty(teamId);
            return (diPersonal && targetPersonal) || (!diPersonal && !targetPersonal && di.TeamId == teamId);
        }

        bool PanelHas(PanelItem panel)
        {
            if (panel.DashboardItems != null && panel.DashboardItems.Any(SameScope)) return true;
            if (panel.ChildPanels != null)
                foreach (var child in panel.ChildPanels)
                    if (PanelHas(child)) return true;
            return false;
        }

        foreach (var win in Manager.Windows)
            foreach (var panel in win.Panels)
                if (PanelHas(panel)) return true;
        return Manager.BackgroundDashboardItems.Any(SameScope);
    }

    public Task<bool> CheckVarKeyAsync(string varKey, string? teamId)
        => Composition.AppContainer.Resolve<DataVariableService>().CheckAsync(varKey, teamId);

    public List<string> VariableCandidates()
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in LoadVariableRows().Select(v => v.Item.VarKey!))
            if (seen.Add(key)) candidates.Add(key);
        foreach (var it in Composition.AppContainer.Resolve<DataPollingService>().GetAllItems())
            if (!string.IsNullOrEmpty(it.VarKey) && seen.Add(it.VarKey)) candidates.Add(it.VarKey);
        return candidates;
    }

    public Dictionary<string, List<string>> RunningVariableValues()
        => Composition.AppContainer.Resolve<DataPollingService>().GetAllItems()
            .Where(i => !string.IsNullOrEmpty(i.VarKey))
            .GroupBy(i => i.VarKey ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Value ?? "").ToList(), StringComparer.OrdinalIgnoreCase);

    public List<string> ResolveSourceKeys(VariableSet set, List<string> candidates)
        => VariableSetService.ResolveSourceKeys(set, candidates);

    public string ComputeValue(VariableSet set, Dictionary<string, List<string>> running)
        => VariableSetService.ComputeValue(set, running);

    public List<string> SplitPatterns(string text) => VariableSetService.SplitPatterns(text);

    public async Task<List<ScreenTimeRowData>> LoadScreenTimeAsync(string granularity, DateTime? from, DateTime? to)
    {
        var svc = Composition.AppContainer.Resolve<ScreenTimeHourlyService>();
        var rows = svc.Query(granularity, from, to);
        // 云端合并：服务端已排除本机设备（本机数据以本地为准），失败时降级为仅本地
        var cloud = await svc.GetCloudStatsAsync(granularity, from, to);
        if (cloud != null && cloud.Count > 0) rows = rows.Concat(cloud).ToList();

        return rows
            .GroupBy(r => r.Period)
            .OrderByDescending(g => g.Key)
            .Select(g => new ScreenTimeRowData(
                g.Key,
                TimeSpan.FromSeconds(g.Sum(r => r.Seconds)),
                g.OrderByDescending(r => r.Seconds)
                 .Select(r => (r.Process, TimeSpan.FromSeconds(r.Seconds)))
                 .ToList()))
            .ToList();
    }

    public List<DashboardItemRowData> LoadDashboardItems()
    {
        var raw = new List<DashboardItemRowData>();
        foreach (var win in Manager.Windows)
        {
            void Visit(PanelItem p, string path)
            {
                var title = p.Title ?? p.Type.ToString();
                var cur = string.IsNullOrEmpty(path) ? title : $"{path} / {title}";
                if (p.DashboardItems != null)
                    foreach (var item in p.DashboardItems)
                        raw.Add(new DashboardItemRowData(item, $"{win.Name} / {cur}"));
                if (p.ChildPanels != null)
                    foreach (var c in p.ChildPanels) Visit(c, cur);
            }
            foreach (var panel in win.Panels) Visit(panel, "");
        }
        foreach (var item in Manager.BackgroundDashboardItems)
            raw.Add(new DashboardItemRowData(item, Lang.T("settings.backgroundPolling")));

        // 同一数据源（同看板模板 / 同变量）出现在多个窗口时只轮询一个实例，列表同样合并展示
        var merged = new List<DashboardItemRowData>();
        foreach (var row in raw)
        {
            var key = DataPollingService.GetItemIdentity(row.Item);
            int idx = merged.FindIndex(t => DataPollingService.GetItemIdentity(t.Item) == key);
            if (idx >= 0) merged[idx] = new DashboardItemRowData(merged[idx].Item, $"{merged[idx].Source}、{row.Source}");
            else merged.Add(row);
        }
        return merged;
    }

    public string DashboardItemState(DataDashboardItem item) => Composition.AppContainer.Resolve<DataPollingService>().GetItemState(item).ToString();

    public bool HasDashboardConnection(DataDashboardItem item)
        => Composition.AppContainer.Resolve<DataPollingService>().GetConnection(Composition.AppContainer.Resolve<DataPollingService>().GetConnectionKey(item)) != null;

    public void DisconnectDashboardItem(DataDashboardItem item)
        => Composition.AppContainer.Resolve<DataPollingService>().DisconnectConnection(Composition.AppContainer.Resolve<DataPollingService>().GetConnectionKey(item));

    public Task RefreshDashboardItemAsync(DataDashboardItem item)
        => Composition.AppContainer.Resolve<DataPollingService>().RefreshItemAsync(item);

    public void AddBackgroundDashboardItem(DataDashboardItem item)
    {
        Manager.BackgroundDashboardItems.Add(item);
        Manager.Save();
        // 同步到轮询服务
        Composition.AppContainer.Resolve<DataPollingService>().SyncFromConfigs(Manager);
    }

    public bool IsDuplicateDashboardSource(DataDashboardItem item) => Composition.AppContainer.Resolve<DataPollingService>().IsDuplicateSource(item);

    public List<DataTemplate> LoadTemplates() => DataTemplateManager.Load().Templates;

    public List<BrowserOption> LoadBrowsers()
        => Host!.ProgramRegistry.Browsers
            .Select(b => new BrowserOption(b.Id, b.Name,
                b.Profiles.Select(p => (p.Id, p.Name)).ToList()))
            .ToList();

    public Task<List<Team>?> LoadTeamsAsync() => Composition.AppContainer.Resolve<TeamService>().ListTeamsAsync();

    /// <summary>递归遍历所有窗口的全部面板（含分组子面板）</summary>
    private static void WalkPanels(Action<WindowConfig, PanelItem> visit)
    {
        void Recurse(WindowConfig w, PanelItem p)
        {
            visit(w, p);
            if (p.ChildPanels != null)
                foreach (var c in p.ChildPanels) Recurse(w, c);
        }
        foreach (var w in Manager.Windows)
            foreach (var p in w.Panels) Recurse(w, p);
    }
}
