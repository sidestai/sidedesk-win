using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.ViewModels;

namespace SideDesk.Tests;

/// <summary>
/// 「我的数据」相关测试共用的宿主替身（[UI-2] #72 Stage 4d 第十六批）：
/// 内存数据 + 调用记录，覆盖 <see cref="IMyDataSeam"/> 全部成员。
/// </summary>
internal sealed class MyDataSpySeam : IMyDataSeam
{
    // ---------- 概述 ----------
    public MyDataSummary Summary { get; set; } = new(
        0, null, 0, null, LoggedIn: false, PomodoroToday: null,
        LocalVarCount: 0, VariableSetCount: 0, BackgroundVarCount: 0,
        TodoPending: 0, TodoDone: 0, ScreenTimeText: "屏幕时长摘要",
        NotesCount: 0, NotesLatest: null);

    // ---------- 归属 ----------
    public OwnershipContext Ownership { get; set; } = new();
    public string OwnershipTextResult { get; set; } = "个人";
    public string ShareCreatorTextResult { get; set; } = "";
    public string PanelLocationResult { get; set; } = "窗口A / 面板";

    // ---------- 便签 ----------
    public List<StickyRowData> StickyRows { get; } = new();
    public string StickyPreviewText { get; set; } = "预览";
    public Func<StickyNote, string?, bool> StickyMatch { get; set; } = (note, keyword) =>
        string.IsNullOrEmpty(keyword) || note.Content.Contains(keyword, StringComparison.OrdinalIgnoreCase);

    // ---------- 笔记 ----------
    public List<NoteRowData> NoteRows { get; } = new();
    public string NotePreviewText { get; set; } = "笔记预览";

    // ---------- 其它详情 ----------
    public List<ClipboardRowData> ClipboardRows { get; } = new();
    public List<(string Scope, string Type, double Today, double Week, double Month)>? DailyRows { get; set; }
        = new();
    public List<TodoRowData> TodoRows { get; } = new();

    // ---------- 变量 ----------
    public List<VariableRowData> VariableRows { get; } = new();
    public List<VariableSet> VariableSets { get; } = new();
    public Dictionary<string, string?> VariableValues { get; } = new();
    public List<(VariableSet Set, string? Value)> Remotes { get; } = new();
    public List<string> Candidates { get; } = new();
    public Dictionary<string, List<string>> Running { get; } = new();
    public List<string> MatchedKeys { get; } = new();
    public string ComputedValue { get; set; } = "42";
    public bool VarKeyDuplicated { get; set; }
    public bool VarKeyAvailable { get; set; } = true;
    public bool RemoteDeleteOk { get; set; } = true;

    // ---------- 屏幕时长 ----------
    public List<ScreenTimeRowData> ScreenTimeRows { get; } = new();
    public bool ScreenTimeThrows { get; set; }

    // ---------- 看板 ----------
    public List<DashboardItemRowData> DashboardRows { get; } = new();
    public string DashboardState { get; set; } = "Connected";
    public bool DashboardHasConnection { get; set; } = true;
    public bool DuplicateSource { get; set; }
    public List<DataTemplate> Templates { get; } = new();
    public List<BrowserOption> Browsers { get; } = new();
    public List<Team> Teams { get; } = new();

    // ---------- 记录 ----------
    public List<string> Calls { get; } = new();
    public List<DataDashboardItem> AddedItems { get; } = new();
    public List<StickyNote> TickedStickies { get; } = new();

    public MyDataSummary CollectSummary() => Summary;

    public Task<OwnershipContext> LoadOwnershipAsync(IEnumerable<string?> serverIds)
    {
        Calls.Add("ownership");
        return Task.FromResult(Ownership);
    }

    public string OwnershipText(PanelItem panel, OwnershipContext ctx) => OwnershipTextResult;

    public string ShareCreatorText(PanelItem panel, OwnershipContext ctx) => ShareCreatorTextResult;

    public string PanelLocation(WindowConfig window, PanelItem panel) => PanelLocationResult;

    public string FormatDuration(TimeSpan ts) => ts.TotalHours >= 1
        ? Lang.TF("settings.hMin", (int)ts.TotalHours, ts.Minutes)
        : ts.TotalMinutes >= 1 ? Lang.TF("settings.minutesValue", ts.Minutes) : Lang.TF("settings.secondsValue", (int)ts.TotalSeconds);

    public string FormatNum(double v) => v == Math.Floor(v) ? v.ToString("0") : v.ToString("0.#");

    public List<StickyRowData> LoadStickyRows() => StickyRows;

    public void DeleteSticky(StickyRowData row)
    {
        Calls.Add("deleteSticky:" + row.Note.Id);
        StickyRows.Remove(row);
    }

    public void TouchSticky(StickyNote note)
    {
        Calls.Add("touchSticky:" + note.Id);
        TickedStickies.Add(note);
    }

    public bool StickyMatches(StickyNote note, string? keyword) => StickyMatch(note, keyword);

    public string StickyPreview(StickyNote note) => StickyPreviewText;

    public List<NoteRowData> LoadNoteRows() => NoteRows;

    public void DeleteNote(NoteRowData row)
    {
        Calls.Add("deleteNote:" + row.Note.Id);
        NoteRows.Remove(row);
    }

    public void TouchNote(DeskNote note) => Calls.Add("touchNote:" + note.Id);

    public string NotePreview(DeskNote note) => NotePreviewText;

    public List<ClipboardRowData> LoadClipboardRows() => ClipboardRows;

    public Task<List<(string Scope, string Type, double Today, double Week, double Month)>?> LoadDailyActivityRowsAsync()
    {
        Calls.Add("daily");
        return Task.FromResult(DailyRows);
    }

    public List<TodoRowData> LoadTodoRows() => TodoRows;

    public List<VariableRowData> LoadVariableRows() => VariableRows;

    public List<VariableSet> LoadVariableSets() => VariableSets.ToList();

    public string? VariableSetValue(VariableSet set)
        => VariableValues.TryGetValue(set.VarKey, out var v) ? v : null;

    public string VariableSetOpName(string op) => op switch
    {
        "AVG" => Lang.T("common.average"),
        "MAX" => Lang.T("common.max"),
        "MIN" => Lang.T("common.min"),
        "COUNT" => Lang.T("common.count"),
        _ => Lang.T("common.sum"),
    };

    public List<(VariableSet Set, string? Value)> RemoteVariableSets() => Remotes.ToList();

    public Task PullRemoteVariableSetsAsync()
    {
        Calls.Add("pullRemotes");
        return Task.CompletedTask;
    }

    public Task<bool> DeleteRemoteVariableSetAsync(VariableSet set)
    {
        Calls.Add("deleteRemote:" + set.VarKey);
        return Task.FromResult(RemoteDeleteOk);
    }

    public void DeleteLocalVariableSet(VariableSet set)
    {
        Calls.Add("deleteLocal:" + set.VarKey);
        VariableSets.Remove(set);
    }

    public void AddLocalVariableSet(VariableSet set)
    {
        Calls.Add("addLocal:" + set.VarKey);
        VariableSets.Add(set);
    }

    public bool IsVarKeyDuplicateLocally(string varKey, string? teamId, string? excludeItemId) => VarKeyDuplicated;

    public Task<bool> CheckVarKeyAsync(string varKey, string? teamId)
    {
        Calls.Add($"check:{varKey}:{teamId ?? "<personal>"}");
        return Task.FromResult(VarKeyAvailable);
    }

    public List<string> VariableCandidates() => Candidates.ToList();

    public Dictionary<string, List<string>> RunningVariableValues() => Running;

    public List<string> ResolveSourceKeys(VariableSet set, List<string> candidates) => MatchedKeys.ToList();

    public string ComputeValue(VariableSet set, Dictionary<string, List<string>> running) => ComputedValue;

    public List<string> SplitPatterns(string text)
        => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public Task<List<ScreenTimeRowData>> LoadScreenTimeAsync(string granularity, DateTime? from, DateTime? to)
    {
        Calls.Add("screenTime:" + granularity);
        if (ScreenTimeThrows) throw new InvalidOperationException("读取失败");
        return Task.FromResult(granularity == "year" ? ScreenTimeRows.ToList() : ScreenTimeRows.Where(r => r.Period != "skip").ToList());
    }

    public List<DashboardItemRowData> LoadDashboardItems() => DashboardRows;

    public string DashboardItemState(DataDashboardItem item) => DashboardState;

    public bool HasDashboardConnection(DataDashboardItem item) => DashboardHasConnection;

    public void DisconnectDashboardItem(DataDashboardItem item) => Calls.Add("disconnect:" + item.Label);

    public Task RefreshDashboardItemAsync(DataDashboardItem item)
    {
        Calls.Add("refreshItem:" + item.Label);
        return Task.CompletedTask;
    }

    public void AddBackgroundDashboardItem(DataDashboardItem item)
    {
        Calls.Add("addItem:" + item.Label);
        AddedItems.Add(item);
    }

    public bool IsDuplicateDashboardSource(DataDashboardItem item) => DuplicateSource;

    public List<DataTemplate> LoadTemplates() => Templates.ToList();

    public List<BrowserOption> LoadBrowsers() => Browsers.ToList();

    public Task<List<Team>?> LoadTeamsAsync()
    {
        Calls.Add("teams");
        return Task.FromResult<List<Team>?>(Teams);
    }
}
