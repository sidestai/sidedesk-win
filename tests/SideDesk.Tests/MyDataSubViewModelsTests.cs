using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// 「我的数据」七个详情 VM、看板 VM、添加后台数据项 VM 与变量集编辑 VM 的单测
/// （[UI-2] #72 Stage 4d 第十六批；共用替身见 <see cref="MyDataSpySeam"/>）。
/// <para>
/// 整改前这七块 UI 全是命令式搭窗（详情窗口 ×6、看板窗口、添加后台数据项对话框、
/// 变量集创建对话框 + 变量多选弹窗），零测试覆盖。现在呈现与命令都在 VM。
/// 文本断言一律用 <c>Lang.T</c> / <c>Lang.TF</c> 现算期望值。
/// </para>
/// </summary>
public class MyDataSubViewModelsTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    private static string TF(string key, params object?[] args) => SideDesk.Framework.Lang.TF(key, args);

    // ==================== 造数据 ====================

    private static PanelItem Panel(string id, PanelType type = PanelType.StickyNotes, string? title = null, string? serverId = null)
        => new() { Id = id, Type = type, Title = title, ServerId = serverId };

    private static StickyNote Note(string id, string content, DateTime updatedAt)
        => new() { Id = id, Content = content, UpdatedAt = updatedAt };

    private static DeskNote DNote(string id, string content, DateTime updatedAt)
        => new() { Id = id, Content = content, UpdatedAt = updatedAt };

    private static ClipboardSavedItem Clip(string content, string type, DateTime savedAt)
        => new() { Content = content, ContentType = type, SavedAt = savedAt };

    private static TodoItem Todo(string text, bool done, DateTime createdAt, DateTime? due = null)
        => new() { Text = text, IsDone = done, CreatedAt = createdAt, DueTime = due, Description = text + " 详情" };

    private static DataDashboardItem VarItem(string varKey, string label, string value, string? teamId = null, string? teamName = null)
        => new() { VarKey = varKey, Label = label, Value = value, TeamId = teamId, TeamName = teamName };

    // ==================== 便签详情 ====================

    [Fact]
    public async Task 便签详情_加载渲染行并带归属与时间()
    {
        var seam = new MyDataSpySeam { OwnershipTextResult = "团队「甲」", PanelLocationResult = "窗口A / 便签" };
        var when = new DateTime(2026, 10, 3, 8, 0, 0);
        seam.StickyRows.Add(new StickyRowData(Panel("p1"), Note("n1", "买牛奶", when), "窗口A / 便签"));
        seam.StickyPreviewText = "买牛奶";
        var vm = new StickyDetailViewModel(seam, (row, saved) => { });

        await vm.LoadAsync();

        Assert.Single(vm.Rows);
        Assert.False(vm.StatusVisible);
        Assert.Equal("买牛奶", vm.Rows[0].Title);
        Assert.Equal(TF("settings.itemUpdatedSummary", "窗口A / 便签", "团队「甲」", when), vm.Rows[0].Sub);
        Assert.True(vm.Rows[0].IsActivatable);
        Assert.Single(vm.Rows[0].Actions);
        Assert.Equal(T("common.delete"), vm.Rows[0].Actions[0].Text);
    }

    [Fact]
    public async Task 便签详情_过滤关键词_命中与未命中两种空态()
    {
        var seam = new MyDataSpySeam { StickyPreviewText = "预览" };
        seam.StickyRows.Add(new StickyRowData(Panel("p1"), Note("n1", "买牛奶", DateTime.Now), "位置"));
        seam.StickyMatch = (note, keyword) => keyword == null || keyword == "牛奶";
        var vm = new StickyDetailViewModel(seam, (row, saved) => { });
        await vm.LoadAsync();

        vm.ApplyFilter("牛奶");
        Assert.Single(vm.Rows);

        vm.ApplyFilter("面包");
        Assert.Empty(vm.Rows);
        Assert.True(vm.StatusVisible);
        Assert.Equal(T("sticky.searchNoMatch"), vm.StatusText);

        vm.ApplyFilter(null);
        Assert.Single(vm.Rows);
    }

    [Fact]
    public async Task 便签详情_无数据空态与删除确认()
    {
        var seam = new MyDataSpySeam();
        var vm = new StickyDetailViewModel(seam, (row, saved) => { });
        await vm.LoadAsync();
        Assert.True(vm.StatusVisible);
        Assert.Equal(T("settings.noStickyNotesAdd"), vm.StatusText);

        var note = Note("n1", "内容", DateTime.Now);
        seam.StickyRows.Add(new StickyRowData(Panel("p1"), note, "位置"));
        await vm.LoadAsync();

        vm.Confirm = _ => false;
        vm.Delete(seam.StickyRows[0]);
        Assert.DoesNotContain(seam.Calls, c => c.StartsWith("deleteSticky"));

        var asked = new List<string>();
        vm.Confirm = msg => { asked.Add(msg); return true; };
        vm.Delete(seam.StickyRows[0]);
        Assert.Contains(asked, m => m.StartsWith(TF("sticky.deleteNoteConfirm", note.Preview)));
        Assert.Contains("deleteSticky:n1", seam.Calls);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task 便签详情_编辑回调后回写时间戳()
    {
        var seam = new MyDataSpySeam();
        var note = Note("n1", "内容", DateTime.Now);
        seam.StickyRows.Add(new StickyRowData(Panel("p1"), note, "位置"));
        StickyRowData? opened = null;
        Action? saved = null;
        var vm = new StickyDetailViewModel(seam, (row, onSaved) => { opened = row; saved = onSaved; });
        await vm.LoadAsync();

        vm.OpenEditor(seam.StickyRows[0]);
        Assert.NotNull(opened);
        Assert.NotNull(saved);

        saved!();
        Assert.Contains("touchSticky:n1", seam.Calls);
    }

    // ==================== 笔记详情 ====================

    [Fact]
    public async Task 笔记详情_加载渲染行并带归属与时间()
    {
        var seam = new MyDataSpySeam { OwnershipTextResult = "团队「甲」", PanelLocationResult = "窗口A / 笔记" };
        var when = new DateTime(2026, 10, 6, 8, 0, 0);
        seam.NoteRows.Add(new NoteRowData(Panel("p1", PanelType.Notes), DNote("n1", "写周报", when), "窗口A / 笔记"));
        seam.NotePreviewText = "写周报";
        var vm = new NotesDetailViewModel(seam, (row, saved) => { });

        await vm.LoadAsync();

        Assert.Single(vm.Rows);
        Assert.False(vm.StatusVisible);
        Assert.Equal("写周报", vm.Rows[0].Title);
        Assert.Equal(TF("settings.itemUpdatedSummary", "窗口A / 笔记", "团队「甲」", when), vm.Rows[0].Sub);
        Assert.True(vm.Rows[0].IsActivatable);
        Assert.Single(vm.Rows[0].Actions);
        Assert.Equal(T("common.delete"), vm.Rows[0].Actions[0].Text);
    }

    [Fact]
    public async Task 笔记详情_无数据空态与删除确认()
    {
        var seam = new MyDataSpySeam();
        var vm = new NotesDetailViewModel(seam, (row, saved) => { });
        await vm.LoadAsync();
        Assert.True(vm.StatusVisible);
        Assert.Equal(T("settings.noNotesAdd"), vm.StatusText);

        var note = DNote("n1", "内容", DateTime.Now);
        seam.NoteRows.Add(new NoteRowData(Panel("p1", PanelType.Notes), note, "位置"));
        await vm.LoadAsync();

        vm.Confirm = _ => false;
        vm.Delete(seam.NoteRows[0]);
        Assert.DoesNotContain(seam.Calls, c => c.StartsWith("deleteNote"));

        var asked = new List<string>();
        vm.Confirm = msg => { asked.Add(msg); return true; };
        vm.Delete(seam.NoteRows[0]);
        Assert.Contains(asked, m => m.StartsWith(TF("notes.deleteNoteConfirm", note.Preview)));
        Assert.Contains("deleteNote:n1", seam.Calls);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task 笔记详情_编辑回调后回写时间戳()
    {
        var seam = new MyDataSpySeam();
        var note = DNote("n1", "内容", DateTime.Now);
        seam.NoteRows.Add(new NoteRowData(Panel("p1", PanelType.Notes), note, "位置"));
        NoteRowData? opened = null;
        Action? saved = null;
        var vm = new NotesDetailViewModel(seam, (row, onSaved) => { opened = row; saved = onSaved; });
        await vm.LoadAsync();

        vm.OpenEditor(seam.NoteRows[0]);
        Assert.NotNull(opened);
        Assert.NotNull(saved);

        saved!();
        Assert.Contains("touchNote:n1", seam.Calls);
    }

    // ==================== 剪贴板 / 每日活跃 / 待办 ====================

    [Fact]
    public async Task 剪贴板详情_渲染行与截断()
    {
        var seam = new MyDataSpySeam { OwnershipTextResult = "个人" };
        seam.ClipboardRows.Add(new ClipboardRowData(Panel("p1"), Clip(new string('x', 120) + "\n第二行", "Text", new DateTime(2026, 10, 3, 10, 0, 0)), "位置"));
        var vm = new ClipboardDetailViewModel(seam);

        await vm.LoadAsync();

        Assert.Single(vm.Rows);
        Assert.Equal(60, vm.Rows[0].Title.Length - 1);          // 60 字 + 省略号
        Assert.EndsWith("…", vm.Rows[0].Title);
        Assert.Contains("Text", vm.Rows[0].Sub);
        Assert.Contains("位置", vm.Rows[0].Sub);
        Assert.Contains(TF("settings.savedAtTime", "2026-10-03 10:00"), vm.Rows[0].Sub);
    }

    [Fact]
    public async Task 剪贴板详情_空态()
    {
        var vm = new ClipboardDetailViewModel(new MyDataSpySeam());

        await vm.LoadAsync();

        Assert.True(vm.StatusVisible);
        Assert.Equal(T("settings.noClipboardFavoritesAdd"), vm.StatusText);
    }

    [Fact]
    public async Task 每日活跃详情_未登录提示()
    {
        var seam = new MyDataSpySeam { DailyRows = null };
        var vm = new DailyActivityDetailViewModel(seam);

        await vm.LoadAsync();

        Assert.Equal(T("settings.notLoggedInDaily"), vm.StatusText);
    }

    [Fact]
    public async Task 每日活跃详情_渲染行与空表()
    {
        var seam = new MyDataSpySeam
        {
            DailyRows = new List<(string, string, double, double, double)> { ("个人", "番茄", 3, 12, 40) },
        };
        var vm = new DailyActivityDetailViewModel(seam);

        await vm.LoadAsync();

        Assert.Single(vm.Rows);
        Assert.Equal("番茄", vm.Rows[0].Title);
        Assert.Equal(TF("settings.usageSummary", "个人", "3", "12", "40"), vm.Rows[0].Sub);

        seam.DailyRows = new List<(string, string, double, double, double)>();
        await vm.LoadAsync();
        Assert.Equal(T("settings.noDailyActivityRecords"), vm.StatusText);
    }

    [Fact]
    public async Task 待办详情_未完成在前且带勾选图标()
    {
        var seam = new MyDataSpySeam { OwnershipTextResult = "个人" };
        var done = Todo("已完成", true, new DateTime(2026, 10, 1, 9, 0, 0));
        var pending = Todo("待办一", false, new DateTime(2026, 10, 2, 9, 0, 0), due: new DateTime(2026, 10, 5, 18, 0, 0));
        seam.TodoRows.Add(new TodoRowData(Panel("p1"), done, "位置"));
        seam.TodoRows.Add(new TodoRowData(Panel("p1"), pending, "位置"));
        var vm = new TodoDetailViewModel(seam);

        await vm.LoadAsync();

        Assert.Equal(new[] { "待办一", "已完成" }, vm.Rows.Select(r => r.Title).ToArray());
        Assert.True(vm.Rows[0].ShowCheckIcon);
        Assert.False(vm.Rows[0].IsDone);
        Assert.True(vm.Rows[1].IsDone);
        Assert.Contains(TF("settings.dueAtTime", "10-05 18:00"), vm.Rows[0].Sub);
        Assert.Equal("待办一 详情", vm.Rows[0].Tooltip);
    }

    [Fact]
    public async Task 待办详情_空态()
    {
        var vm = new TodoDetailViewModel(new MyDataSpySeam());

        await vm.LoadAsync();

        Assert.Equal(T("settings.noTodosAddThe"), vm.StatusText);
    }

    // ==================== 数据变量详情 ====================

    [Fact]
    public async Task 变量详情_本地变量与本地云端变量集()
    {
        var seam = new MyDataSpySeam { OwnershipTextResult = "个人 · 创作者 甲" };
        seam.VariableRows.Add(new VariableRowData(Panel("p1", PanelType.DataDashboard), VarItem("q.cnt", "计数", "7"), "窗口A / 看板"));
        seam.VariableSets.Add(new VariableSet { VarKey = "总额", Op = "SUM", Pattern = "q.*", TeamId = null });
        seam.VariableValues["总额"] = "128";
        seam.Remotes.Add((new VariableSet { VarKey = "远端集", Op = "AVG", TeamName = "甲组", TeamId = "t1" }, "9"));
        var vm = new VariableDetailViewModel(seam, () => false);

        await Task.Delay(20);   // ctor 里的加载是 fire-and-forget

        Assert.True(vm.HasTopAction);
        Assert.Equal(T("settings.createVariableSetButton"), vm.TopActionText);
        Assert.Contains("pullRemotes", seam.Calls);
        Assert.Equal(3, vm.Rows.Count);
        Assert.Contains(vm.Rows, r => r.Title == "q.cnt");
        var local = vm.Rows.Single(r => r.Title == "总额");
        Assert.Contains(T("common.sum"), local.Sub);
        Assert.Contains(TF("settings.wildcardLabel", "q.*"), local.Sub);
        Assert.Contains(TF("settings.currentValueLabel", "128"), local.Sub);
        var remote = vm.Rows.Single(r => r.Title == "远端集");
        Assert.Contains(TF("settings.teamNamed", "甲组"), remote.Sub);
    }

    [Fact]
    public async Task 变量详情_删除本地与云端变量集()
    {
        var seam = new MyDataSpySeam();
        var localSet = new VariableSet { VarKey = "本地集", Op = "SUM" };
        var remoteSet = new VariableSet { VarKey = "远端集", Op = "SUM", TeamId = "t1" };
        seam.VariableSets.Add(localSet);
        seam.Remotes.Add((remoteSet, null));
        var vm = new VariableDetailViewModel(seam, () => false);
        await Task.Delay(20);
        vm.Confirm = msg => msg.StartsWith(TF("settings.deleteVariableSet", "本地集"));

        vm.Rows.Single(r => r.Title == "本地集").Actions[0].Command.Execute(null);
        await Task.Delay(20);
        Assert.Contains("deleteLocal:本地集", seam.Calls);
        Assert.DoesNotContain("deleteRemote:远端集", seam.Calls);

        vm.Confirm = msg => msg.StartsWith(TF("settings.deleteCloudVariableSet", "远端集"));
        vm.Rows.Single(r => r.Title == "远端集").Actions[0].Command.Execute(null);
        await Task.Delay(20);
        Assert.Contains("deleteRemote:远端集", seam.Calls);
    }

    [Fact]
    public async Task 变量详情_云端删除失败时提示()
    {
        var seam = new MyDataSpySeam { RemoteDeleteOk = false };
        seam.Remotes.Add((new VariableSet { VarKey = "远端集", Op = "SUM", TeamId = "t1" }, null));
        var alerts = new List<(string Msg, string Title)>();
        var vm = new VariableDetailViewModel(seam, () => false) { Alert = (msg, title, warn) => alerts.Add((msg, title)) };
        await Task.Delay(20);
        vm.Confirm = _ => true;

        vm.Rows[0].Actions[0].Command.Execute(null);
        await Task.Delay(30);

        Assert.Contains((T("settings.deletionFailedPleaseTry"), T("common.notice")), alerts);
    }

    [Fact]
    public async Task 变量详情_创建按钮回调后重载()
    {
        var seam = new MyDataSpySeam();
        int calls = 0;
        var vm = new VariableDetailViewModel(seam, () => { calls++; return true; });
        await Task.Delay(20);

        vm.TopActionCommand!.Execute(null);
        await Task.Delay(30);

        Assert.Equal(1, calls);
        Assert.Equal(2, seam.Calls.Count(c => c == "pullRemotes"));   // 构造一次 + 重载一次
    }

    // ==================== 屏幕时长详情 ====================

    [Fact]
    public void 屏幕时长详情_四个页签且默认选中小时()
    {
        var vm = new ScreenTimeDetailViewModel(new MyDataSpySeam());

        Assert.True(vm.HasTabs);
        Assert.Equal(4, vm.Tabs.Count);
        Assert.Equal(T("common.hours"), vm.Tabs[0].Text);
        Assert.True(vm.Tabs[0].IsActive);
        Assert.False(vm.Tabs[1].IsActive);
    }

    [Fact]
    public async Task 屏幕时长详情_渲染总计行与粒度单位()
    {
        var seam = new MyDataSpySeam();
        seam.ScreenTimeRows.Add(new ScreenTimeRowData("2026-10-03", TimeSpan.FromHours(2),
            new List<(string Process, TimeSpan Duration)> { ("chrome", TimeSpan.FromHours(1.5)), ("code", TimeSpan.FromMinutes(30)) }));
        var vm = new ScreenTimeDetailViewModel(seam);
        await vm.RenderAsync("day", DateTime.Today.AddDays(-29), null);

        Assert.Contains("screenTime:day", seam.Calls);
        Assert.Equal(2, vm.Rows.Count);                                    // 总计行 + 一个时间桶
        Assert.StartsWith(TF("common.totalValue", seam.FormatDuration(TimeSpan.FromHours(2))), vm.Rows[0].Title);
        Assert.Contains(T("common.days"), vm.Rows[0].Sub);
        Assert.Contains("chrome", vm.Rows[1].Sub);
        Assert.Contains("Top：", vm.Rows[1].Sub);
    }

    [Fact]
    public async Task 屏幕时长详情_切换页签按粒度渲染()
    {
        var seam = new MyDataSpySeam();
        seam.ScreenTimeRows.Add(new ScreenTimeRowData("2024", TimeSpan.FromHours(5), new List<(string, TimeSpan)> { ("chrome", TimeSpan.FromHours(5)) }));
        var vm = new ScreenTimeDetailViewModel(seam);

        vm.Tabs[3].SelectCommand.Execute(null);
        await Task.Delay(50);

        Assert.Contains("screenTime:year", seam.Calls);
        Assert.True(vm.Tabs[3].IsActive);
        Assert.Contains(TF("settings.sym535c", "2024"), vm.Rows[1].Title);
    }

    [Fact]
    public async Task 屏幕时长详情_空态与读取失败()
    {
        var vm = new ScreenTimeDetailViewModel(new MyDataSpySeam());
        await vm.RenderAsync("hour", DateTime.Today, null);
        Assert.Equal(T("settings.noScreenTimeRecords"), vm.StatusText);

        var seam = new MyDataSpySeam { ScreenTimeThrows = true };
        var vm2 = new ScreenTimeDetailViewModel(seam);
        await vm2.RenderAsync("hour", DateTime.Today, null);
        Assert.Equal(T("settings.readScreenTimeFailed"), vm2.StatusText);
    }

    // ==================== 我的数据看板窗口 ====================

    [Fact]
    public void 看板_空态()
    {
        var vm = new MyDataDashboardViewModel(new MyDataSpySeam());

        Assert.Empty(vm.Rows);
        Assert.True(vm.StatusVisible);
        Assert.Equal(T("settings.noDashboardItemsAdd"), vm.StatusText);
    }

    [Fact]
    public void 看板_行状态分类与断开按钮可见性()
    {
        var seam = new MyDataSpySeam { DashboardState = "Error", DashboardHasConnection = false };
        seam.DashboardRows.Add(new DashboardItemRowData(VarItem("q.cnt", "计数", "7"), "窗口A / 看板"));
        var vm = new MyDataDashboardViewModel(seam);

        Assert.False(vm.StatusVisible);
        var row = vm.Rows[0];
        Assert.Equal("计数  =  7", row.TitleText);
        Assert.Contains(TF("crash.contextVariable", "q.cnt"), row.SubText);
        Assert.True(row.IsError);
        Assert.False(row.IsConnected);
        Assert.Equal("#EF4444", row.StateColor);
        Assert.False(row.HasDisconnect);
        Assert.Equal("Error", row.StateText);
    }

    [Fact]
    public void 看板_刷新与断开命令()
    {
        var seam = new MyDataSpySeam { DashboardState = "Connected" };
        seam.DashboardRows.Add(new DashboardItemRowData(VarItem("q.cnt", "计数", "7"), "窗口A"));
        var vm = new MyDataDashboardViewModel(seam);
        Assert.Equal("#22C55E", vm.Rows[0].StateColor);
        Assert.True(vm.Rows[0].HasDisconnect);

        vm.Rows[0].DisconnectCommand.Execute(null);
        Assert.Contains("disconnect:计数", seam.Calls);

        vm.Rows[0].RefreshCommand.Execute(null);
        Assert.Contains("refreshItem:计数", seam.Calls);
    }

    [Fact]
    public void 看板_添加回调成功后刷新()
    {
        var seam = new MyDataSpySeam { DashboardState = "Disconnected" };
        var vm = new MyDataDashboardViewModel(seam);
        int calls = 0;
        vm.AddItem = () => { calls++; seam.DashboardRows.Add(new DashboardItemRowData(VarItem("n", "新项", "1"), "后台轮询")); return true; };

        vm.AddItemCommand.Execute(null);

        Assert.Equal(1, calls);
        Assert.Single(vm.Rows);
        Assert.Equal("#8E8E8E", vm.Rows[0].StateColor);
    }

    // ==================== 添加后台数据项窗口 ====================

    private static MyDataSpySeam AddItemSeam()
    {
        var seam = new MyDataSpySeam();
        seam.Templates.Add(new DataTemplate
        {
            Id = "t1",
            Name = "模板一",
            Category = "开发",       // DisplayTag 是只读计算属性（市场来源回退「市场」，否则显示分类）
            TargetUrl = "https://example.com",
            Selector = "//div",
            SelectorType = "xpath",
            RefreshIntervalSeconds = 30,
            TeamId = "team-1",
            DefaultBrowserId = "b2",
            DefaultProfileId = "p2",
        });
        seam.Browsers.Add(new BrowserOption("b1", "浏览器一", new List<(string, string)> { ("p1", "默认") }));
        seam.Browsers.Add(new BrowserOption("b2", "浏览器二", new List<(string, string)> { ("p2", "工作") }));
        seam.Teams.Add(new Services.Team { Id = "team-1", Name = "甲组" });
        return seam;
    }

    [Fact]
    public async Task 添加项_选中模板预填名称团队与浏览器()
    {
        var seam = AddItemSeam();
        var vm = new AddBackgroundDashItemViewModel(seam);
        await Task.Delay(20);   // 团队列表异步加载

        Assert.Equal(2, vm.TemplateOptions.Count);   // 无模板 + 模板一
        vm.SelectedTemplateIndex = 1;

        Assert.Equal("模板一", vm.NameText);
        Assert.Equal(1, vm.SelectedTeamIndex);        // 甲组（team-1）
        Assert.Equal(2, vm.SelectedBrowserIndex);     // 浏览器二（b2）
        Assert.Equal(0, vm.SelectedProfileIndex);     // b2 只登记了「工作」一个 Profile
        Assert.False(vm.CustomPanelVisible);
        Assert.True(vm.BrowserVisible);
    }

    [Fact]
    public void 添加项_自定义与API的显隐四态()
    {
        var vm = new AddBackgroundDashItemViewModel(AddItemSeam());

        Assert.True(vm.CustomPanelVisible);            // 默认「无模板」（索引 0）→ 自定义区可见
        Assert.True(vm.SelectorVisible);

        vm.SelectedTemplateIndex = 1;                  // 选中模板 → 自定义区隐藏
        Assert.False(vm.CustomPanelVisible);

        vm.SelectedTemplateIndex = 0;                  // 回到「无模板」
        Assert.True(vm.CustomPanelVisible);
        Assert.True(vm.SelectorVisible);
        Assert.False(vm.ApiMethodVisible);

        vm.SelectedModeIndex = 1;                      // API
        Assert.False(vm.SelectorVisible);
        Assert.True(vm.ApiMethodVisible);
        Assert.True(vm.ExtractVisible);
        Assert.False(vm.BrowserVisible);
        Assert.False(vm.PostBodyVisible);

        vm.SelectedMethodIndex = 1;                    // POST
        Assert.True(vm.PostBodyVisible);
    }

    [Fact]
    public async Task 添加项_校验五路()
    {
        var seam = AddItemSeam();
        var vm = new AddBackgroundDashItemViewModel(seam);
        var alerts = new List<string>();
        vm.Alert = (msg, title, warn) => alerts.Add(msg);

        await vm.SaveAsync();                                            // 无模板 → 网址必填
        Assert.Contains(T("settings.enterRequestUrl"), alerts);

        vm.UrlText = "https://a";
        await vm.SaveAsync();                                            // 选择器必填
        Assert.Contains(T("settings.pleaseEnterASelector"), alerts);

        vm.SelectorText = "//x";
        await vm.SaveAsync();                                            // 名称必填
        Assert.Contains(T("settings.pleaseEnterAName"), alerts);

        vm.NameText = "名称";
        await vm.SaveAsync();                                            // 变量名必填
        Assert.Contains(T("settings.pleaseEnterAVariable"), alerts);

        vm.VarKeyText = "q";
        seam.VarKeyDuplicated = true;
        await vm.SaveAsync();                                            // 本地重复
        Assert.Contains(TF("settings.variableNameAlreadyExists", "q"), alerts);

        seam.VarKeyDuplicated = false;
        seam.VarKeyAvailable = false;
        await vm.SaveAsync();                                            // 后端不可用
        Assert.Contains(TF("settings.variableNameAlreadyExists", "q"), alerts);

        seam.VarKeyAvailable = true;
        seam.DuplicateSource = true;
        await vm.SaveAsync();                                            // 重复数据源
        Assert.Contains(T("settings.dashboardSourceAlreadyAdded"), alerts);

        Assert.Empty(seam.AddedItems);
    }

    [Fact]
    public async Task 添加项_保存成功构造数据项()
    {
        var seam = AddItemSeam();
        var vm = new AddBackgroundDashItemViewModel(seam);
        await Task.Delay(20);
        int saved = 0;
        vm.Saved += () => saved++;

        vm.SelectedTemplateIndex = 1;
        vm.VarKeyText = "q.cnt";
        await vm.SaveAsync();

        Assert.Equal(1, saved);
        var item = seam.AddedItems.Single();
        Assert.Equal("模板一", item.Label);
        Assert.Equal("q.cnt", item.VarKey);
        Assert.Equal("t1", item.TemplateId);
        Assert.Equal("https://example.com", item.TargetUrl);
        Assert.Equal(30, item.RefreshIntervalSeconds);
        Assert.Equal("team-1", item.TeamId);
        Assert.Equal("b2", item.BrowserId);
        Assert.Equal("p2", item.ProfileId);
    }

    [Fact]
    public async Task 添加项_无模板自定义保存()
    {
        var seam = AddItemSeam();
        var vm = new AddBackgroundDashItemViewModel(seam);
        await Task.Delay(20);
        vm.SelectedTemplateIndex = 0;
        vm.SelectedModeIndex = 1;                 // API
        vm.SelectedMethodIndex = 1;               // POST
        vm.UrlText = " https://api ";
        vm.PostBodyText = "{a:1}";
        vm.ExtractText = "data.count";
        vm.IntervalText = "3";                    // 低于 5 秒 → 回退 60
        vm.NameText = "接口项";
        vm.VarKeyText = "api.count";

        await vm.SaveAsync();

        var item = seam.AddedItems.Single();
        Assert.Equal("api.count", item.VarKey);
        Assert.Equal("https://api", item.TargetUrl);
        Assert.Equal("", item.Selector);
        Assert.Equal("POST", item.ApiMethod);
        Assert.Equal("{a:1}", item.ApiBody);
        Assert.Equal("data.count", item.ResponseExtract);
        Assert.Null(item.BrowserId);
        Assert.Equal(60, item.RefreshIntervalSeconds);
    }

    // ==================== 变量集编辑窗口 ====================

    [Fact]
    public async Task 变量集_候选加载_勾选写回来源框()
    {
        var seam = new MyDataSpySeam { Candidates = { "q.a", "q.b", "q.count" }, ComputedValue = "10" };
        seam.MatchedKeys.AddRange(new[] { "q.a", "q.b" });
        seam.Running["q.a"] = new List<string> { "1" };
        var vm = new VariableSetEditViewModel(seam);

        await Task.Delay(20);
        Assert.True(vm.HasCandidates);
        Assert.Equal(3, vm.Candidates.Count);

        vm.Candidates[0].IsChecked = true;
        vm.Candidates[1].IsChecked = true;

        Assert.Equal("q.a, q.b", vm.PatternText);
        Assert.Contains(TF("settings.variableMatchSummary", 1, "10"), vm.PreviewText);
    }

    [Fact]
    public async Task 变量集_来源框编辑同步勾选_通配符保留()
    {
        var seam = new MyDataSpySeam { Candidates = { "q.a", "q.b" } };
        seam.MatchedKeys.Add("q.a");
        var vm = new VariableSetEditViewModel(seam);
        await Task.Delay(20);

        vm.PatternText = "q.*, q.a";

        Assert.True(vm.Candidates.Single(c => c.Key == "q.a").IsChecked);
        Assert.False(vm.Candidates.Single(c => c.Key == "q.b").IsChecked);

        // 勾选 q.b 后，通配符 q.* 仍在
        vm.Candidates.Single(c => c.Key == "q.b").IsChecked = true;
        Assert.Equal("q.*, q.a, q.b", vm.PatternText);
    }

    [Fact]
    public async Task 变量集_预览两态()
    {
        var seam = new MyDataSpySeam();
        var vm = new VariableSetEditViewModel(seam);
        await Task.Delay(20);

        vm.PatternText = "q.*";
        Assert.Equal(T("settings.noVariablesMatchedYet"), vm.PreviewText);

        seam.MatchedKeys.Add("q.a");
        vm.SelectedOpIndex = 1;
        Assert.Contains(TF("settings.variableMatchSummary", 1, "42"), vm.PreviewText);
    }

    [Fact]
    public async Task 变量集_校验四路与保存()
    {
        var seam = new MyDataSpySeam { Candidates = { "q.a" }, MatchedKeys = { "q.a" } };
        var vm = new VariableSetEditViewModel(seam);
        var alerts = new List<string>();
        vm.Alert = (msg, title, warn) => alerts.Add(msg);
        await Task.Delay(20);

        await vm.SaveAsync();                                          // 名称必填
        Assert.Contains(T("settings.pleaseEnterAVariable"), alerts);

        vm.NameText = "我的集";
        await vm.SaveAsync();                                          // 来源必填
        Assert.Contains(T("settings.pleaseEnterAWildcard"), alerts);

        vm.PatternText = "q.a";
        seam.VarKeyDuplicated = true;
        await vm.SaveAsync();                                          // 本地重复
        Assert.Contains(TF("settings.variableNameAlreadyExists", "我的集"), alerts);

        seam.VarKeyDuplicated = false;
        seam.VarKeyAvailable = false;
        await vm.SaveAsync();                                          // 后端不可用
        Assert.Contains(TF("settings.variableNameAlreadyExists", "我的集"), alerts);
        Assert.Empty(seam.VariableSets);

        seam.VarKeyAvailable = true;
        seam.Teams.Add(new Services.Team { Id = "t1", Name = "甲组" });
        var vm2 = new VariableSetEditViewModel(seam);
        await Task.Delay(20);
        int saved = 0;
        vm2.Saved += () => saved++;
        vm2.NameText = "团队集";
        vm2.PatternText = "q.a";
        vm2.SelectedTeamIndex = 1;                                     // 甲组
        vm2.SelectedOpIndex = 2;                                       // MAX（SUM/AVG/MAX/MIN/COUNT）
        await vm2.SaveAsync();

        Assert.Equal(1, saved);
        var set = seam.VariableSets.Single();
        Assert.Equal("团队集", set.VarKey);
        Assert.Equal("MAX", set.Op);
        Assert.Equal("q.a", set.Pattern);
        Assert.Equal("t1", set.TeamId);
        Assert.Equal("甲组", set.TeamName);
    }
}
