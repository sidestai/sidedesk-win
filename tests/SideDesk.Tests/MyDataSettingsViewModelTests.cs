using System;
using System.Linq;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// MyDataSettingsViewModel（设置-我的数据页概述）单测（[UI-2] #72 Stage 4d 第十六批）。
/// <para>
/// 整改前六张卡片由 <c>SettingsWindow.MyData.cs</c> 的 <c>BuildMyDataCards</c> 命令式搭建、
/// 摘要由 <c>UpdateMyDataCards</c> 逐项写入 <c>Dictionary&lt;string, TextBlock&gt;</c>，零测试覆盖。
/// 现在数据经 <see cref="IMyDataSeam"/> 注入替身（见 <see cref="MyDataSpySeam"/>），
/// 卡片与摘要都在 VM，打开详情 / 看板窗口经属性注入。
/// 文本断言一律用 <c>Lang.T</c> / <c>Lang.TF</c> 现算期望值。
/// </para>
/// </summary>
public class MyDataSettingsViewModelTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    private static string TF(string key, params object?[] args) => SideDesk.Framework.Lang.TF(key, args);

    private sealed class Fixture
    {
        public MyDataSpySeam Seam { get; } = new();
        public System.Collections.Generic.List<string> OpenedDetails { get; } = new();
        public int DashboardOpens { get; private set; }

        public MyDataSettingsViewModel Build()
        {
            var vm = new MyDataSettingsViewModel(Seam)
            {
                OpenDetail = kind => OpenedDetails.Add(kind),
                OpenDashboard = () => DashboardOpens++,
            };
            return vm;
        }
    }

    [Fact]
    public void 构造_七张卡片_顺序与图标齐备()
    {
        var f = new Fixture();

        var vm = f.Build();

        Assert.Equal(new[] { "sticky", "clipboard", "daily", "variable", "todo", "screentime", "notes" },
            vm.Cards.Select(c => c.Kind).ToArray());
        Assert.All(vm.Cards, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Title));
            Assert.False(string.IsNullOrWhiteSpace(c.IconData));   // 图标已从 emoji 改为 SVG 路径
        });
        Assert.Equal(T("common.stickyNotes"), vm.Cards[0].Title);
        Assert.Equal("TODO", vm.Cards[4].Title);
        Assert.Equal(T("common.notes"), vm.Cards[6].Title);
    }

    [Fact]
    public void 摘要_便签与剪贴板_有数据与无数据两路()
    {
        var f = new Fixture();
        f.Seam.Summary = f.Seam.Summary with
        {
            StickyCount = 0,
            ClipboardCount = 0,
        };

        var vm = f.Build();
        Assert.Equal(T("settings.noStickyNotes"), vm.Cards[0].Summary);
        Assert.Equal(T("settings.noFavorites"), vm.Cards[1].Summary);

        var when = new DateTime(2026, 10, 3, 9, 30, 0);
        f.Seam.Summary = f.Seam.Summary with { StickyCount = 4, StickyLatest = when, ClipboardCount = 2, ClipboardLatest = when };
        vm.Refresh();

        Assert.Equal(TF("settings.templatesSummary", 4, when), vm.Cards[0].Summary);
        Assert.Equal(TF("settings.favoritesSummary", 2, when), vm.Cards[1].Summary);
    }

    [Fact]
    public void 摘要_每日活跃_三路()
    {
        var f = new Fixture();
        f.Seam.Summary = f.Seam.Summary with { LoggedIn = false };
        var vm = f.Build();
        Assert.Equal(T("settings.notLoggedInData"), vm.Cards[2].Summary);

        f.Seam.Summary = f.Seam.Summary with { LoggedIn = true, PomodoroToday = 3 };
        vm.Refresh();
        Assert.Equal(TF("settings.cloudRecordsPomodorosToday", f.Seam.FormatNum(3)), vm.Cards[2].Summary);

        f.Seam.Summary = f.Seam.Summary with { PomodoroToday = null };
        vm.Refresh();
        Assert.Equal(T("settings.cloudRecordsClickFor"), vm.Cards[2].Summary);
    }

    [Fact]
    public void 摘要_变量与待办与屏幕时长()
    {
        var f = new Fixture();
        var vm = f.Build();
        Assert.Equal(T("settings.noVariableDefinitions"), vm.Cards[3].Summary);
        Assert.Equal(T("settings.noTodos"), vm.Cards[4].Summary);
        Assert.Equal("屏幕时长摘要", vm.Cards[5].Summary);

        f.Seam.Summary = f.Seam.Summary with
        {
            LocalVarCount = 3, VariableSetCount = 1, BackgroundVarCount = 2, TodoPending = 2, TodoDone = 5,
        };
        vm.Refresh();

        Assert.Equal(TF("settings.variablesInBackground", 4, 2), vm.Cards[3].Summary);
        Assert.Equal(TF("todo.pendingCompletedSummary", 2, 5), vm.Cards[4].Summary);
    }

    [Fact]
    public void 摘要_笔记_有无数据两路()
    {
        var f = new Fixture();
        f.Seam.Summary = f.Seam.Summary with { NotesCount = 0 };
        var vm = f.Build();
        Assert.Equal(T("settings.noNotes"), vm.Cards[6].Summary);

        var when = new DateTime(2026, 10, 6, 8, 0, 0);
        f.Seam.Summary = f.Seam.Summary with { NotesCount = 3, NotesLatest = when };
        vm.Refresh();
        Assert.Equal(TF("settings.templatesSummary", 3, when), vm.Cards[6].Summary);
    }

    [Fact]
    public void 点击卡片_打开对应详情()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.Cards[2].OpenCommand.Execute(null);
        vm.Cards[5].OpenCommand.Execute(null);

        Assert.Equal(new[] { "daily", "screentime" }, f.OpenedDetails.ToArray());
    }

    [Fact]
    public void 看板入口_触发注入()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenDashboardCommand.Execute(null);

        Assert.Equal(1, f.DashboardOpens);
    }

    [Fact]
    public void CreateDetail_七种类型各自返回对应VM()
    {
        var f = new Fixture();
        var vm = f.Build();
        bool CreateSet() => false;

        Assert.IsType<StickyDetailViewModel>(vm.CreateDetail("sticky", (row, saved) => { }, CreateSet));
        Assert.IsType<ClipboardDetailViewModel>(vm.CreateDetail("clipboard", (row, saved) => { }, CreateSet));
        Assert.IsType<DailyActivityDetailViewModel>(vm.CreateDetail("daily", (row, saved) => { }, CreateSet));
        Assert.IsType<VariableDetailViewModel>(vm.CreateDetail("variable", (row, saved) => { }, CreateSet));
        Assert.IsType<TodoDetailViewModel>(vm.CreateDetail("todo", (row, saved) => { }, CreateSet));
        Assert.IsType<ScreenTimeDetailViewModel>(vm.CreateDetail("screentime", (row, saved) => { }, CreateSet));
        Assert.IsType<NotesDetailViewModel>(vm.CreateDetail("notes", (row, saved) => { }, CreateSet));
        Assert.Throws<ArgumentOutOfRangeException>(() => vm.CreateDetail("nope", (row, saved) => { }, CreateSet));
    }

    [Fact]
    public void 看板工厂_记住实例并可被外部刷新()
    {
        var f = new Fixture();
        var vm = f.Build();

        var dashboard = vm.CreateDashboard();
        Assert.NotNull(dashboard);
        int before = f.Seam.Calls.Count(c => c == "ownership");   // 看板刷新不碰归属查询，用调用计数做旁观者断言

        vm.RefreshDashboardIfOpen();                               // 未打开时不应抛异常

        Assert.NotNull(dashboard);
        Assert.Equal(before, f.Seam.Calls.Count(c => c == "ownership"));
    }
}
