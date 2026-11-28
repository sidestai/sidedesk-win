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
/// ModulesSettingsViewModel（设置-数据看板页）单测（[UI-2] #72 Stage 4d 第十二批）。
/// <para>
/// 整改前这些流程散在 <c>SettingsWindow.xaml.cs</c> 的「数据看板 - 数据模版管理」区里：
/// 连接方式读写 AppSettings、扩展插件走服务单例、模板列表靠 <c>templateListPanel.Children.Add</c>
/// 逐行拼 UI（无法测试），零测试覆盖。现在设置与服务调用经 <see cref="IModulesSeam"/> 注入替身，
/// 连接方式对话框 / 模板编辑器 / CDP 结果窗 / 市场 / 帮助 / 确认与提示框经属性注入。
/// 文本断言一律用 <c>Lang.T</c> / <c>Lang.TF</c> 现算期望值，不写死任何语言的译文。
/// </para>
/// </summary>
public class ModulesSettingsViewModelTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    /// <summary>数据看板页宿主替身：内存设置 + 模板表 + 调用记录</summary>
    private sealed class SpySeam : IModulesSeam
    {
        public string Mode { get; set; } = "extension";
        public bool ModeChosen { get; set; }
        public int Port { get; set; } = 9222;
        public string HiddenMode { get; set; } = "headless";
        public bool HiddenAutoLaunch { get; set; } = true;
        public bool Installed { get; set; }
        public string? Version { get; set; }
        public bool UpdateInstalls { get; set; }
        public string CdpResult { get; set; } = "结果文本";
        public List<DataTemplate> UserTemplates { get; } = new();
        public List<DataTemplate> TeamTemplates { get; } = new();
        public List<(string WindowName, DataDashboardItem Item)> DashboardItems { get; } = new();
        public List<string> Calls { get; } = new();
        public bool PublishOk { get; set; } = true;
        public string PublishMsg { get; set; } = "";
        public bool DeleteTeamOk { get; set; } = true;
        public bool SaveTeamOk { get; set; } = true;

        public string DataConnectionMode
        {
            get => Mode;
            set { Calls.Add("mode:" + value); Mode = value; }
        }

        public bool DataConnectionModeChosen
        {
            get => ModeChosen;
            set { Calls.Add("chosen:" + value); ModeChosen = value; }
        }

        public int CdpDebugPort
        {
            get => Port;
            set { Calls.Add("port:" + value); Port = value; }
        }

        public string HiddenBrowserMode
        {
            get => HiddenMode;
            set { Calls.Add("hidden:" + value); HiddenMode = value; }
        }

        public bool EnableAutoLaunchHiddenBrowser
        {
            get => HiddenAutoLaunch;
            set { Calls.Add("autoLaunch:" + value); HiddenAutoLaunch = value; }
        }

        public void Save() => Calls.Add("save");

        public bool ExtensionInstalled => Installed;

        public string? ExtensionVersion => Version;

        public void UninstallExtension()
        {
            Calls.Add("uninstall");
            Installed = false;
        }

        public Task UpdateExtensionAsync()
        {
            Calls.Add("updateExtension");
            if (UpdateInstalls)
            {
                Installed = true;
                Version = "1.2.3";
            }
            return Task.CompletedTask;
        }

        public Task<string> TestCdpConnectionAsync(int port)
        {
            Calls.Add("testCdp:" + port);
            return Task.FromResult(CdpResult);
        }

        public void EnsureWebSocketServerRunning() => Calls.Add("ensureWs");

        public void PushTasksToExtensions() => Calls.Add("pushTasks");

        public string UserTemplatesFilePath => @"C:\u\user-templates.json";

        public List<DataTemplate> LoadUserTemplates() => new List<DataTemplate>(UserTemplates);

        public Task<List<DataTemplate>> LoadTeamTemplatesAsync()
        {
            Calls.Add("loadTeamTemplates");
            return Task.FromResult(TeamTemplates);
        }

        public void SaveUserTemplate(DataTemplate template)
        {
            Calls.Add("saveTemplate:" + template.Name);
            if (!UserTemplates.Contains(template)) UserTemplates.Add(template);
        }

        public void RemoveFromUserTemplateFile(string templateId)
        {
            Calls.Add("removeFile:" + templateId);
            UserTemplates.RemoveAll(t => t.Id == templateId);
        }

        public void MarkTemplateDeleted(string templateId) => Calls.Add("markDeleted:" + templateId);

        public Task<(bool Ok, string Msg)> DeleteTeamTemplateAsync(string teamId, string templateId)
        {
            Calls.Add($"deleteTeam:{teamId}:{templateId}");
            return Task.FromResult((DeleteTeamOk, DeleteTeamOk ? "" : "后端失败"));
        }

        public Task<(bool Ok, string Msg)> PublishMarketTemplateAsync(DataTemplate template)
        {
            Calls.Add("publishMarket:" + template.Name);
            return Task.FromResult((PublishOk, PublishMsg));
        }

        public Task<(bool Ok, string Msg)> SaveTeamTemplateAsync(DataTemplate template)
        {
            Calls.Add("saveTeamTemplate:" + template.Name);
            return Task.FromResult((SaveTeamOk, SaveTeamOk ? "" : "后端失败"));
        }

        public Task<List<Services.Team>?> ListTeamsAsync()
        {
            Calls.Add("listTeams");
            return Task.FromResult<List<Services.Team>?>(new List<Services.Team>());
        }

        public List<(string WindowName, DataDashboardItem Item)> EnumerateDashboardItems() => DashboardItems;
    }

    private sealed class Fixture
    {
        public SpySeam Seam { get; } = new();
        public List<(string Msg, string Title)> Alerts { get; } = new();
        public List<(string Msg, string Title)> Confirms { get; } = new();
        public bool ConfirmResult { get; set; } = true;
        public string? PickedMode { get; set; }
        public string? CdpTitle { get; private set; }
        public string? CdpText { get; private set; }
        public int MarketOpens { get; private set; }
        public int HelpOpens { get; private set; }
        public bool EditorSaves { get; set; }

        public ModulesSettingsViewModel Build()
        {
            var vm = new ModulesSettingsViewModel(Seam)
            {
                Confirm = (msg, title) => { Confirms.Add((msg, title)); return ConfirmResult; },
                Alert = (msg, title, warn) => Alerts.Add((msg, title)),
                PickDataMode = () => PickedMode,
                EditTemplateAsync = () => Task.FromResult(EditorSaves),
                ShowCdpResult = (title, text) => { CdpTitle = title; CdpText = text; },
                OpenMarket = () => MarketOpens++,
                OpenHelp = () => HelpOpens++,
            };
            return vm;
        }
    }

    private static DataTemplate Tpl(string id, string name, string? teamId = null, string? source = null, bool published = false)
        => new()
        {
            Id = id,
            Name = name,
            Description = "说明",
            Category = "开发",
            TargetUrl = "https://example.com",
            Selector = "//div",
            TeamId = teamId,
            Source = source,
            MarketPublished = published,
        };

    [Fact]
    public async Task 构造_按设置填充连接方式且不落盘()
    {
        var f = new Fixture();
        f.Seam.Mode = "cdp";
        f.Seam.Port = 9333;
        f.Seam.Installed = true;
        f.Seam.Version = "2.0.0";

        var vm = f.Build();

        Assert.False(vm.IsExtensionMode);
        Assert.True(vm.IsCdpMode);
        Assert.True(vm.CdpSectionVisible);
        Assert.True(vm.CdpTestVisible);
        Assert.Equal("9333", vm.CdpPortText);
        Assert.Equal("v2.0.0", vm.ExtensionStatusText);
        Assert.Empty(f.Seam.Calls);              // 加载不落盘
    }

    [Fact]
    public void 未安装扩展_显示未安装文案()
    {
        var f = new Fixture();
        var vm = f.Build();

        Assert.Equal(T("settings.extensionNotInstalled"), vm.ExtensionStatusText);
    }

    [Fact]
    public void 切到CDP_记录用户选择并卸载插件()
    {
        var f = new Fixture();
        f.Seam.Installed = true;
        var vm = f.Build();

        vm.IsCdpMode = true;

        Assert.Contains("chosen:True", f.Seam.Calls);       // 手动切换记为用户明确选择
        Assert.Contains("mode:cdp", f.Seam.Calls);
        Assert.Contains("ensureWs", f.Seam.Calls);          // WS 桥始终保持运行
        Assert.Contains("uninstall", f.Seam.Calls);
        Assert.DoesNotContain("pushTasks", f.Seam.Calls);   // 只有切到插件模式才推任务
        Assert.True(vm.CdpSectionVisible);
    }

    [Fact]
    public async Task 切到插件模式_推任务且自动安装()
    {
        var f = new Fixture();
        f.Seam.Mode = "cdp";
        f.Seam.UpdateInstalls = true;
        var vm = f.Build();
        await Task.Delay(20);                               // 等 fire-and-forget 的自动安装

        vm.IsExtensionMode = true;
        await Task.Delay(30);

        Assert.Contains("mode:extension", f.Seam.Calls);
        Assert.Contains("pushTasks", f.Seam.Calls);
        Assert.Contains("updateExtension", f.Seam.Calls);
        Assert.False(vm.CdpSectionVisible);
        Assert.False(vm.CdpTestVisible);
    }

    [Fact]
    public void 重读设置_不触发用户选择标记()
    {
        var f = new Fixture();
        f.Seam.Installed = true;      // 已安装 → 重读不会触发自动安装
        var vm = f.Build();

        vm.RefreshModeSettings();

        Assert.DoesNotContain("chosen:True", f.Seam.Calls);
        Assert.DoesNotContain("mode:", string.Join("|", f.Seam.Calls));
    }

    [Fact]
    public async Task 帮助对话框_确认后按所选模式切换()
    {
        var f = new Fixture();
        var vm = f.Build();
        f.PickedMode = "cdp";

        await vm.OpenDataModeHelpAsync();

        Assert.Contains("chosen:True", f.Seam.Calls);
        Assert.Contains("mode:cdp", f.Seam.Calls);
        Assert.True(vm.IsCdpMode);
    }

    [Fact]
    public async Task 帮助对话框_取消则不变更()
    {
        var f = new Fixture();
        var vm = f.Build();
        f.PickedMode = null;

        await vm.OpenDataModeHelpAsync();

        Assert.DoesNotContain("chosen:True", f.Seam.Calls);
    }

    [Fact]
    public async Task 更新插件_成功后显示版本_失败显示失败()
    {
        var f = new Fixture();
        f.Seam.UpdateInstalls = true;
        var vm = f.Build();

        await vm.UpdateExtensionAsync();
        Assert.Equal(SideDesk.Framework.Lang.TF("settings.extensionInstallSuccess", "1.2.3"), vm.ExtensionStatusText);
        Assert.True(vm.UpdateExtensionEnabled);

        f.Seam.Installed = false;          // 模拟未安装且更新失败 → 走失败分支
        f.Seam.UpdateInstalls = false;
        await vm.UpdateExtensionAsync();
        Assert.Equal(SideDesk.Framework.Lang.TF("settings.extensionUpdateFailed", T("settings.extensionNotInstalled")),
            vm.ExtensionStatusText);
    }

    [Fact]
    public void 提交CDP端口_合法落盘非法回退()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.CdpPortText = " 9333 ";
        vm.ApplyCdpPortCommand.Execute(null);
        Assert.Contains("port:9333", f.Seam.Calls);
        Assert.Contains("save", f.Seam.Calls);

        vm.CdpPortText = "70000";
        vm.ApplyCdpPort();
        Assert.Equal("9333", vm.CdpPortText);

        vm.CdpPortText = "abc";
        vm.ApplyCdpPort();
        Assert.Equal("9333", vm.CdpPortText);
    }

    [Fact]
    public async Task 测试CDP连接_端口取输入框并弹出结果窗()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.CdpPortText = "9444";
        f.Seam.CdpResult = "标签页列表";

        await vm.TestCdpConnectionAsync();

        Assert.Contains("testCdp:9444", f.Seam.Calls);
        Assert.Equal(T("settings.cdpConnectionTest"), f.CdpTitle);
        Assert.Equal("标签页列表", f.CdpText);
    }

    [Fact]
    public async Task 刷新模板_本地与团队合并且团队去重()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("local1", "本地一"));
        f.Seam.TeamTemplates.Add(Tpl("local1", "本地一（团队重复）", teamId: "t1"));
        f.Seam.TeamTemplates.Add(Tpl("remote1", "别人的模板", teamId: "t1"));
        var vm = f.Build();

        await vm.RefreshTemplatesAsync();

        Assert.Equal(3, vm.Templates.Count);   // 本地一（个人）+ 本地一的团队副本（同 Id 但队伍不同，不算重复）+ 别人的模板
        Assert.True(vm.HasTemplates);
        Assert.Contains(vm.Templates, r => r.Name == "别人的模板" && r.SourceIsAccent);
    }

    [Fact]
    public async Task 模板行_来源标签与自建判定()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("a", "自建", published: true));
        f.Seam.UserTemplates.Add(Tpl("b", "市场下载", source: "market"));
        f.Seam.UserTemplates.Add(Tpl("c", "团队模板", teamId: "t1"));
        var vm = f.Build();

        await vm.RefreshTemplatesAsync();

        var self = vm.Templates.Single(r => r.Name == "自建");
        Assert.True(self.IsSelfBuilt);
        Assert.False(self.SourceIsAccent);
        Assert.Equal(T("data.tplUpdateToMarket"), self.UploadButtonText);   // 已发布 → 「更新到市场」
        Assert.Equal("[开发] 说明", self.DescriptionText);
        Assert.Contains("https://example.com", self.StatusText);

        Assert.False(vm.Templates.Single(r => r.Name == "市场下载").IsSelfBuilt);
        var team = vm.Templates.Single(r => r.Name == "团队模板");
        Assert.False(team.IsSelfBuilt);
        Assert.Equal("t1", team.TeamId);
    }

    [Fact]
    public async Task 上传市场_确认后标记并落盘_取消则不做()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("a", "自建"));
        var vm = f.Build();
        await vm.RefreshTemplatesAsync();
        var row = vm.Templates.Single();

        f.ConfirmResult = false;
        await vm.PublishTemplateAsync(row);
        Assert.DoesNotContain("publishMarket:自建", f.Seam.Calls);

        f.ConfirmResult = true;
        await vm.PublishTemplateAsync(row);
        Assert.Contains("publishMarket:自建", f.Seam.Calls);
        Assert.Contains("saveTemplate:自建", f.Seam.Calls);        // 标记 MarketPublished 后落盘
        Assert.True(row.Model.MarketPublished);
        Assert.Contains((T("data.tplUploadedToMarket"), T("common.notice")), f.Alerts);
    }

    [Fact]
    public async Task 上传市场_失败提示后端消息()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("a", "自建"));
        f.Seam.PublishOk = false;
        f.Seam.PublishMsg = "服务器忙";
        var vm = f.Build();
        await vm.RefreshTemplatesAsync();

        await vm.PublishTemplateAsync(vm.Templates.Single());

        Assert.Contains((SideDesk.Framework.Lang.TF("data.tplUploadMarketFailed", "服务器忙"), T("common.notice")), f.Alerts);
    }

    [Fact]
    public async Task 删除模板_本地与黑名单并同步团队后端()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("a", "团队模板", teamId: "t1"));
        var vm = f.Build();
        await vm.RefreshTemplatesAsync();

        await vm.RemoveTemplateAsync(vm.Templates.Single());

        Assert.Contains("removeFile:a", f.Seam.Calls);
        Assert.Contains("markDeleted:a", f.Seam.Calls);
        Assert.Contains("deleteTeam:t1:a", f.Seam.Calls);
    }

    [Fact]
    public async Task 删除模板_团队后端失败仅提示不阻断()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("a", "团队模板", teamId: "t1"));
        f.Seam.DeleteTeamOk = false;
        var vm = f.Build();
        await vm.RefreshTemplatesAsync();

        await vm.RemoveTemplateAsync(vm.Templates.Single());

        Assert.Contains((SideDesk.Framework.Lang.TF("data.templateDeletedTeamFailed", "后端失败"), T("common.notice")), f.Alerts);
        Assert.Contains("removeFile:a", f.Seam.Calls);
    }

    [Fact]
    public async Task 从看板导入_去重后新增并提示()
    {
        var f = new Fixture();
        f.Seam.UserTemplates.Add(Tpl("existing", "已有", teamId: null));   // 同 URL + Selector
        f.Seam.DashboardItems.Add(("窗口A", new DataDashboardItem { Label = "已存在项", TargetUrl = "https://example.com", Selector = "//div" }));
        f.Seam.DashboardItems.Add(("窗口A", new DataDashboardItem { Label = "新项", TargetUrl = "https://other.com", Selector = "//span", RefreshIntervalSeconds = 30 }));
        var vm = f.Build();

        await vm.ImportFromDashboardAsync();

        Assert.Contains("saveTemplate:新项", f.Seam.Calls);
        Assert.DoesNotContain("saveTemplate:已存在项", f.Seam.Calls);
        Assert.Contains(f.Alerts, a => a.Msg.StartsWith(SideDesk.Framework.Lang.TF("settings.importedDashboardItemsAs", 1)));
    }

    [Fact]
    public async Task 从看板导入_无可导入项时提示()
    {
        var f = new Fixture();
        var vm = f.Build();

        await vm.ImportFromDashboardAsync();

        Assert.Contains((T("settings.noNewDashboardItems"), T("common.notice")), f.Alerts);
    }

    [Fact]
    public async Task 新建模板_保存成功后刷新列表()
    {
        var f = new Fixture();
        f.EditorSaves = true;
        var vm = f.Build();

        await vm.AddTemplateAsync();

        Assert.Contains("loadTeamTemplates", f.Seam.Calls);
    }

    [Fact]
    public async Task 新建模板_取消不刷新()
    {
        var f = new Fixture();
        f.EditorSaves = false;
        var vm = f.Build();

        await vm.AddTemplateAsync();

        Assert.DoesNotContain("loadTeamTemplates", f.Seam.Calls);
    }

    [Fact]
    public void 隐藏浏览器模式_切换落盘()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.HiddenBrowserIndex = 1;
        Assert.Contains("hidden:hidden", f.Seam.Calls);

        vm.HiddenBrowserIndex = 0;
        Assert.Contains("hidden:headless", f.Seam.Calls);
    }

    [Fact]
    public void 打开市场_调用注入入口()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenMarketCommand.Execute(null);

        Assert.Equal(1, f.MarketOpens);
    }

    [Fact]
    public void 打开帮助_调用注入入口()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.OpenHelp?.Invoke();

        Assert.Equal(1, f.HelpOpens);
    }
}
