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
/// DataTemplateEditorViewModel（新建数据模板编辑器）单测（[UI-2] #72 Stage 4d 第十二批）。
/// <para>
/// 整改前这是 <c>SettingsWindow.DataTemplates.cs</c> 里命令式搭窗口的 <c>AddTemplate_Click</c>
/// （约 480 行，含 click 闭包里的校验与组装），无法测试；现在结构在 XAML、流程在 VM，
/// 团队列表 / 模板落盘 / 团队模板发布经 <see cref="IModulesSeam"/> 注入替身。
/// 文本断言一律用 <c>Lang.T</c> / <c>Lang.TF</c> 现算期望值。
/// </para>
/// </summary>
public class DataTemplateEditorViewModelTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    /// <summary>编辑器宿主替身：只覆写编辑器用到的那几项能力</summary>
    private sealed class SpySeam : IModulesSeam
    {
        /// <summary>隐藏浏览器自动拉起开关（接口既有成员，替身此前漏实现导致整工程编译不过，#595）。</summary>
        public bool EnableAutoLaunchHiddenBrowser { get; set; }
        public List<DataTemplate> Saved { get; } = new();
        public List<DataTemplate> TeamSaved { get; } = new();
        public List<Services.Team> Teams { get; } = new();
        public List<string> Calls { get; } = new();
        public bool TeamSaveOk { get; set; } = true;
        public string TeamSaveMsg { get; set; } = "后端失败";

        // 未被编辑器使用的成员：最小实现
        public string DataConnectionMode { get; set; } = "extension";
        public bool DataConnectionModeChosen { get; set; }
        public int CdpDebugPort { get; set; } = 9222;
        public string HiddenBrowserMode { get; set; } = "headless";
        public void Save() { }
        public bool ExtensionInstalled => false;
        public string? ExtensionVersion => null;
        public void UninstallExtension() { }
        public Task UpdateExtensionAsync() => Task.CompletedTask;
        public Task<string> TestCdpConnectionAsync(int port) => Task.FromResult("");
        public void EnsureWebSocketServerRunning() { }
        public void PushTasksToExtensions() { }
        public string UserTemplatesFilePath => @"C:\u\user-templates.json";
        public List<DataTemplate> LoadUserTemplates() => new();
        public Task<List<DataTemplate>> LoadTeamTemplatesAsync() => Task.FromResult(new List<DataTemplate>());
        public void RemoveFromUserTemplateFile(string templateId) { }
        public void MarkTemplateDeleted(string templateId) { }
        public Task<(bool Ok, string Msg)> DeleteTeamTemplateAsync(string teamId, string templateId) => Task.FromResult((true, ""));
        public Task<(bool Ok, string Msg)> PublishMarketTemplateAsync(DataTemplate template) => Task.FromResult((true, ""));
        public List<(string WindowName, DataDashboardItem Item)> EnumerateDashboardItems() => new();

        public void SaveUserTemplate(DataTemplate template)
        {
            Calls.Add("save:" + template.Name);
            Saved.Add(template);
        }

        public Task<(bool Ok, string Msg)> SaveTeamTemplateAsync(DataTemplate template)
        {
            Calls.Add("saveTeam:" + template.Name);
            TeamSaved.Add(template);
            return Task.FromResult((TeamSaveOk, TeamSaveOk ? "" : TeamSaveMsg));
        }

        public Task<List<Services.Team>?> ListTeamsAsync()
        {
            Calls.Add("listTeams");
            return Task.FromResult<List<Services.Team>?>(Teams);
        }
    }

    private sealed class Fixture
    {
        public SpySeam Seam { get; } = new();
        public List<(string Msg, string Title)> Alerts { get; } = new();
        public int SavedEvents { get; private set; }
        public int CancelledEvents { get; private set; }

        public DataTemplateEditorViewModel Build()
        {
            var vm = new DataTemplateEditorViewModel(Seam)
            {
                Alert = (msg, title, warn) => Alerts.Add((msg, title)),
            };
            vm.Saved += () => SavedEvents++;
            vm.Cancelled += () => CancelledEvents++;
            return vm;
        }
    }

    private static void FillValidPoint(TemplatePointViewModel p, string url = "https://example.com")
    {
        p.TargetUrl = url;
        p.SelectorText = "//div[@id='x']";
    }

    [Fact]
    public void 构造_默认一条数据点位且摘要正确()
    {
        var f = new Fixture();

        var vm = f.Build();

        Assert.Equal(T("settings.newDataTemplate"), vm.TitleText);
        Assert.Single(vm.Points);
        Assert.Equal(SideDesk.Framework.Lang.TF("data.dataPointIndex", 1), vm.Points[0].HeaderText);
        Assert.False(vm.Points[0].CanRemove);          // 仅剩一条时不可删
        Assert.Equal(T("data.displayFormatSection") + " ▸", vm.StyleToggleText);
        Assert.False(vm.StyleExpanded);
        Assert.Single(vm.TeamOptions);                 // 仅「个人」
        Assert.Equal(T("common.personal"), vm.TeamOptions[0]);
    }

    [Fact]
    public void 数据点位_增删与序号重排()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.AddPointCommand.Execute(null);
        Assert.Equal(2, vm.Points.Count);
        Assert.True(vm.Points[0].CanRemove);
        Assert.Equal(SideDesk.Framework.Lang.TF("data.dataPointIndex", 2), vm.Points[1].HeaderText);

        vm.RemovePointCommand.Execute(vm.Points[0]);
        Assert.Single(vm.Points);
        Assert.Equal(SideDesk.Framework.Lang.TF("data.dataPointIndex", 1), vm.Points[0].HeaderText);
        Assert.False(vm.Points[0].CanRemove);

        vm.RemovePointCommand.Execute(vm.Points[0]);   // 最后一条删不掉
        Assert.Single(vm.Points);
    }

    [Fact]
    public void 折叠标题_随展开状态变化()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ToggleStyleCommand.Execute(null);
        Assert.True(vm.StyleExpanded);
        Assert.Equal(T("data.displayFormatSection") + " ▾", vm.StyleToggleText);

        var point = vm.Points[0];
        point.ToggleAdvCommand.Execute(null);
        Assert.True(point.AdvExpanded);
        Assert.Equal(T("advanced.advancedOptions") + " ▾", point.AdvToggleText);
    }

    [Fact]
    public async Task 校验_名称必填否则不落盘()
    {
        var f = new Fixture();
        var vm = f.Build();
        FillValidPoint(vm.Points[0]);

        bool ok = await vm.SaveAsync();

        Assert.False(ok);
        Assert.Contains((T("data.templatePointValidation"), T("common.notice")), f.Alerts);
        Assert.Empty(f.Seam.Saved);
        Assert.Equal(0, f.SavedEvents);
    }

    [Fact]
    public async Task 校验_点位缺选择器或网址则不合格()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.NameText = "模板一";
        vm.Points[0].TargetUrl = "https://example.com";   // 只填网址，缺选择器

        bool ok = await vm.SaveAsync();

        Assert.False(ok);
        Assert.Empty(f.Seam.Saved);

        FillValidPoint(vm.Points[0]);
        vm.AddPointCommand.Execute(null);                 // 第二点留空
        Assert.False(await vm.SaveAsync());
        Assert.Empty(f.Seam.Saved);
    }

    [Fact]
    public async Task 保存_组装字段并镜像首点位()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.NameText = "  我的模板  ";
        vm.DescriptionText = " 说明 ";
        vm.CategoryText = " 开发 ";
        vm.ValueFormatText = " 共 {0} 条 ";
        vm.LabelField.ColorHex = "#FF0000";
        vm.LabelField.FontSizeText = "14";
        vm.LabelField.Bold = true;
        vm.ValueField.ColorHex = "#00FF00";
        vm.ValueField.FontSizeText = "abc";              // 非法 → 0
        vm.AlignIndex = 2;
        FillValidPoint(vm.Points[0]);
        vm.Points[0].IntervalText = "5";                 // 低于下限 → 10
        vm.Points[0].RegexText = "  ";
        vm.Points[0].FormatText = " {1} ";
        vm.AddPointCommand.Execute(null);
        FillValidPoint(vm.Points[1], "https://other.com");
        vm.Points[1].SelectorTypeIndex = 1;              // CSS

        bool ok = await vm.SaveAsync();

        Assert.True(ok);
        var tpl = f.Seam.Saved.Single();
        Assert.Equal("我的模板", tpl.Name);
        Assert.Equal("说明", tpl.Description);
        Assert.Equal("开发", tpl.Category);
        Assert.Equal("共 {0} 条", tpl.ValueFormat);
        Assert.Equal("#FF0000", tpl.LabelColor);
        Assert.Equal(14, tpl.LabelFontSize);
        Assert.True(tpl.LabelBold);
        Assert.Equal("#00FF00", tpl.ValueColor);
        Assert.Equal(0, tpl.ValueFontSize);              // 非法字号 → 默认
        Assert.Equal("Right", tpl.HorizontalAlignment);
        Assert.Equal(2, tpl.Selectors.Count);
        Assert.Equal(10, tpl.Selectors[0].RefreshIntervalSeconds);
        Assert.Null(tpl.Selectors[0].ExtractRegex);      // 空白 → null
        Assert.Equal("{1}", tpl.Selectors[0].ExtractFormat);
        Assert.Equal("css", tpl.Selectors[1].SelectorType);
        // 旧版单点位字段镜像首点位
        Assert.Equal(tpl.Selectors[0].TargetUrl, tpl.TargetUrl);
        Assert.Equal(tpl.Selectors[0].Selector, tpl.Selector);
        Assert.Equal(tpl.Selectors[0].RefreshIntervalSeconds, tpl.RefreshIntervalSeconds);
        Assert.Null(tpl.TeamId);
        Assert.Equal(1, f.SavedEvents);
    }

    [Fact]
    public async Task 保存_间隔非法回退保底10()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.NameText = "模板";
        FillValidPoint(vm.Points[0]);
        vm.Points[0].IntervalText = "abc";

        await vm.SaveAsync();

        // int.TryParse 失败会把 out 置 0 → 低于下限 → 保底 10（与整改前一致）
        Assert.Equal(10, f.Seam.Saved.Single().Selectors[0].RefreshIntervalSeconds);
    }

    [Fact]
    public async Task 初始化_加载团队到下拉()
    {
        var f = new Fixture();
        f.Seam.Teams.Add(new Services.Team { Id = "t1", Name = "团队一" });
        f.Seam.Teams.Add(new Services.Team { Id = "t2", Name = "团队二" });
        var vm = f.Build();

        await vm.InitializeAsync();

        Assert.Equal(3, vm.TeamOptions.Count);
        Assert.Equal("团队一", vm.TeamOptions[1]);
        Assert.Equal("团队二", vm.TeamOptions[2]);
    }

    [Fact]
    public async Task 保存_团队模板同步发布到后端()
    {
        var f = new Fixture();
        f.Seam.Teams.Add(new Services.Team { Id = "t1", Name = "团队一" });
        var vm = f.Build();
        await vm.InitializeAsync();
        vm.NameText = "团队模板";
        FillValidPoint(vm.Points[0]);
        vm.SelectedTeamIndex = 1;

        bool ok = await vm.SaveAsync();

        Assert.True(ok);
        var tpl = f.Seam.Saved.Single();
        Assert.Equal("t1", tpl.TeamId);
        Assert.Equal("团队一", tpl.TeamName);
        Assert.Single(f.Seam.TeamSaved);
        Assert.Equal(1, f.SavedEvents);
    }

    [Fact]
    public async Task 保存_团队发布失败仅提示不阻断()
    {
        var f = new Fixture();
        f.Seam.Teams.Add(new Services.Team { Id = "t1", Name = "团队一" });
        f.Seam.TeamSaveOk = false;
        f.Seam.TeamSaveMsg = "服务器忙";
        var vm = f.Build();
        await vm.InitializeAsync();
        vm.NameText = "团队模板";
        FillValidPoint(vm.Points[0]);
        vm.SelectedTeamIndex = 1;

        bool ok = await vm.SaveAsync();

        Assert.True(ok);                                  // 本地已保存 → 仍算成功
        Assert.Contains((SideDesk.Framework.Lang.TF("data.templateSavedPublishFailed", "服务器忙"), T("common.notice")), f.Alerts);
        Assert.Equal(1, f.SavedEvents);
    }

    [Fact]
    public void 取消_触发取消事件()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.CancelCommand.Execute(null);

        Assert.Equal(1, f.CancelledEvents);
        Assert.Equal(0, f.SavedEvents);
    }

    [Fact]
    public void 打开帮助_调用注入入口()
    {
        var f = new Fixture();
        int helps = 0;
        var vm = f.Build();
        vm.OpenHelp = () => helps++;

        vm.OpenHelpCommand.Execute(null);

        Assert.Equal(1, helps);
    }

    [Fact]
    public void 色板_点选写入颜色并关闭弹层()
    {
        var f = new Fixture();
        var vm = f.Build();
        var field = vm.LabelField;

        field.ToggleSwatchCommand.Execute(null);
        Assert.True(field.SwatchOpen);

        field.PickColorCommand.Execute("#3498DB");

        Assert.Equal("#3498DB", field.ColorHex);
        Assert.False(field.SwatchOpen);
        Assert.Equal("#3498DB", field.SwatchBackground);

        field.ColorHex = "";
        Assert.Null(field.SwatchBackground);              // 空串不参与背景绑定
    }

    [Fact]
    public async Task 保存后再保存_各自生成新模板()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.NameText = "模板";
        FillValidPoint(vm.Points[0]);

        await vm.SaveAsync();
        await vm.SaveAsync();

        Assert.Equal(2, f.Seam.Saved.Count);
        Assert.NotEqual(f.Seam.Saved[0].Id, f.Seam.Saved[1].Id);   // 每次新建独立 ID
    }
}
