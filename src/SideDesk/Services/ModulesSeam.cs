using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 数据看板页（设置-模块页）的宿主能力（默认实现走 AppSettings 与各服务单例；单测注入替身）。
/// <para>
/// 整改前这些调用直接写在 <c>SettingsWindow.xaml.cs</c> 的「数据看板 - 数据模版管理」区里：
/// 连接方式读写 AppSettings、扩展插件走 <c>BrowserExtensionService</c>、CDP 自检走
/// <c>CdpBrowserService</c>、模板读写走 <c>DataTemplateManager</c> 与 <c>TeamService</c>。
/// </para>
/// </summary>
public interface IModulesSeam
{
    // ---------- 设置 ----------

    /// <summary>数据连接方式："extension"（浏览器扩展，默认）或 "cdp"</summary>
    string DataConnectionMode { get; set; }

    /// <summary>用户是否已明确选择过连接方式（选择后新增数据看板不再弹选择对话框）</summary>
    bool DataConnectionModeChosen { get; set; }

    /// <summary>CDP 调试端口</summary>
    int CdpDebugPort { get; set; }

    /// <summary>隐藏浏览器启动模式："headless" 或 "hidden"</summary>
    string HiddenBrowserMode { get; set; }

    /// <summary>是否自动拉起隐藏浏览器（找不到匹配 tab 时；默认开）</summary>
    bool EnableAutoLaunchHiddenBrowser { get; set; }

    /// <summary>落盘当前设置</summary>
    void Save();

    // ---------- 浏览器扩展 ----------

    /// <summary>扩展是否已安装</summary>
    bool ExtensionInstalled { get; }

    /// <summary>已安装扩展的版本号（未安装返回 null）</summary>
    string? ExtensionVersion { get; }

    /// <summary>卸载扩展</summary>
    void UninstallExtension();

    /// <summary>检查并更新（下载 / 解压 / 注册浏览器）；不抛异常</summary>
    Task UpdateExtensionAsync();

    // ---------- CDP ----------

    /// <summary>测试 CDP 连接并生成结果文本（列出浏览器标签页；失败返回错误说明）</summary>
    Task<string> TestCdpConnectionAsync(int port);

    // ---------- 基础设施 ----------

    /// <summary>确保 WebSocket 桥服务在运行（19191，插件市场与编辑器依赖；CDP 模式下也不停）</summary>
    void EnsureWebSocketServerRunning();

    /// <summary>把数据任务清单推给已连接的浏览器扩展（切到插件模式时调用）</summary>
    void PushTasksToExtensions();

    // ---------- 数据模板 ----------

    /// <summary>用户自建模板文件路径（删除单条时用）</summary>
    string UserTemplatesFilePath { get; }

    /// <summary>本地模板（个人 + 本地团队模板）</summary>
    List<DataTemplate> LoadUserTemplates();

    /// <summary>拉取各团队的远程模板（其他成员创建），失败返回空表</summary>
    Task<List<DataTemplate>> LoadTeamTemplatesAsync();

    /// <summary>保存（新增或覆盖）用户模板</summary>
    void SaveUserTemplate(DataTemplate template);

    /// <summary>从用户模板文件里删除一条（内置模板不在该文件中）</summary>
    void RemoveFromUserTemplateFile(string templateId);

    /// <summary>把模板 ID 加入内置模板删除黑名单（内置模板随版本部署恢复，删除记录持久化）</summary>
    void MarkTemplateDeleted(string templateId);

    /// <summary>团队模板同步删除到后端</summary>
    Task<(bool Ok, string Msg)> DeleteTeamTemplateAsync(string teamId, string templateId);

    /// <summary>把模板发布到公共市场</summary>
    Task<(bool Ok, string Msg)> PublishMarketTemplateAsync(DataTemplate template);

    /// <summary>把模板同步发布为该团队模板</summary>
    Task<(bool Ok, string Msg)> SaveTeamTemplateAsync(DataTemplate template);

    // ---------- 团队与看板数据 ----------

    /// <summary>拉取团队列表（失败返回 null）</summary>
    Task<List<Services.Team>?> ListTeamsAsync();

    /// <summary>枚举当前所有看板里的数据项（含所属窗口名，供「从看板导入」）</summary>
    List<(string WindowName, DataDashboardItem Item)> EnumerateDashboardItems();
}

/// <summary>seam 的真实实现：AppSettings + 各服务单例直通。</summary>
internal sealed class ModulesSeam : IModulesSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static SideDesk.Settings S => Host!.AppSettings;

    public string DataConnectionMode
    {
        get => S.DataConnectionMode;
        set => S.DataConnectionMode = value;
    }

    public bool DataConnectionModeChosen
    {
        get => S.DataConnectionModeChosen;
        set => S.DataConnectionModeChosen = value;
    }

    public int CdpDebugPort
    {
        get => S.CdpDebugPort;
        set => S.CdpDebugPort = value;
    }

    public string HiddenBrowserMode
    {
        get => S.HiddenBrowserMode;
        set => S.HiddenBrowserMode = value;
    }

    public bool EnableAutoLaunchHiddenBrowser
    {
        get => S.EnableAutoLaunchHiddenBrowser;
        set => S.EnableAutoLaunchHiddenBrowser = value;
    }

    public void Save() => S.Save();

    public bool ExtensionInstalled => Composition.AppContainer.Resolve<Services.BrowserExtensionService>().IsInstalled;

    public string? ExtensionVersion => Composition.AppContainer.Resolve<Services.BrowserExtensionService>().GetInstalledVersion();

    public void UninstallExtension() => Composition.AppContainer.Resolve<Services.BrowserExtensionService>().Uninstall();

    public async Task UpdateExtensionAsync()
    {
        try
        {
            await Composition.AppContainer.Resolve<Services.BrowserExtensionService>().CheckAndUpdateAsync();
        }
        catch
        {
            // 更新失败由调用方读 ExtensionInstalled / ExtensionVersion 判定并提示（与整改前一致）
        }
    }

    public async Task<string> TestCdpConnectionAsync(int port)
    {
        string resultText;
        try
        {
            // 复用已缓存的 WebSocket CDP 连接（避免重复新建连接触发浏览器弹窗）
            var client = await Composition.AppContainer.Resolve<Services.CdpBrowserService>().GetOrConnectBrowserAsync(port);
            if (client == null)
            {
                resultText = Framework.Lang.TF("settings.cdpConnectFailedDetail", port, port);
            }
            else
            {
                var targets = await client.SendCommandAsync(ChromeProtocol.Domains.Target.GetTargets());
                var pages = targets.TargetInfos.Where(t => t.Type == "page").ToList();

                if (pages.Count == 0)
                {
                    resultText = Framework.Lang.TF("settings.cdpConnectedNoTabs", port);
                }
                else
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine(Framework.Lang.TF("settings.cdpConnectedTabSummary", port, pages.Count));
                    sb.AppendLine(new string('─', 40));
                    int idx = 1;
                    foreach (var tab in pages)
                    {
                        var title = string.IsNullOrEmpty(tab.Title) ? Framework.Lang.T("settings.untitled") : tab.Title;
                        sb.AppendLine($"{idx}. {title}");
                        sb.AppendLine($"   {tab.Url}");
                        idx++;
                    }
                    resultText = sb.ToString();
                }
            }
        }
        catch (Exception ex)
        {
            resultText = Framework.Lang.TF("settings.cdpConnectFailed", ex.Message, port);
        }
        return resultText;
    }

    public void EnsureWebSocketServerRunning()
    {
        try
        {
            if (!Composition.AppContainer.Resolve<Services.WebSocketServerService>().IsRunning)
                Composition.AppContainer.Resolve<Services.WebSocketServerService>().Start();
        }
        catch
        {
            // 端口占用等异常不阻断模式切换（与整改前一致）
        }
    }

    public void PushTasksToExtensions() => Composition.AppContainer.Resolve<Services.DataPollingService>().PushTasksToExtensions();

    public string UserTemplatesFilePath => DataTemplateManager.UserTemplatesFilePath;

    public List<DataTemplate> LoadUserTemplates() => DataTemplateManager.LoadUserTemplates();

    public async Task<List<DataTemplate>> LoadTeamTemplatesAsync()
    {
        var result = new List<DataTemplate>();
        try
        {
            var teams = await Composition.AppContainer.Resolve<Services.TeamService>().ListTeamsAsync();
            if (teams == null) return result;
            foreach (var team in teams)
            {
                var remote = await Composition.AppContainer.Resolve<Services.TeamService>().GetTeamTemplatesAsync(team.Id);
                if (remote == null) continue;
                foreach (var r in remote)
                {
                    result.Add(new DataTemplate
                    {
                        Id = r.LocalId,
                        Name = r.Name,
                        Description = r.Description,
                        Category = r.Category,
                        TargetUrl = r.TargetUrl,
                        Selector = r.Selector,
                        SelectorType = r.SelectorType,
                        RefreshIntervalSeconds = r.RefreshInterval,
                        TeamId = team.Id,
                        TeamName = team.Name,
                    });
                }
            }
        }
        catch
        {
            // 团队模板拉取失败不阻断本地模板展示（与整改前一致）
        }
        return result;
    }

    public void SaveUserTemplate(DataTemplate template) => DataTemplateManager.Load().SaveUserTemplate(template);

    public void RemoveFromUserTemplateFile(string templateId)
    {
        var userFile = DataTemplateManager.UserTemplatesFilePath;
        if (!System.IO.File.Exists(userFile)) return;
        try
        {
            var json = System.IO.File.ReadAllText(userFile);
            var list = Newtonsoft.Json.JsonConvert.DeserializeObject<List<DataTemplate>>(json) ?? new();
            list.RemoveAll(t => t.Id == templateId);
            System.IO.File.WriteAllText(userFile,
                Newtonsoft.Json.JsonConvert.SerializeObject(list, Newtonsoft.Json.Formatting.Indented));
        }
        catch
        {
            // 文件损坏等异常不阻断删除流程（黑名单仍会记录，与整改前一致）
        }
    }

    public void MarkTemplateDeleted(string templateId) => DataTemplateManager.MarkDeleted(templateId);

    public Task<(bool Ok, string Msg)> DeleteTeamTemplateAsync(string teamId, string templateId)
        => Composition.AppContainer.Resolve<Services.TeamService>().DeleteTeamTemplateAsync(teamId, templateId);

    public Task<(bool Ok, string Msg)> PublishMarketTemplateAsync(DataTemplate template)
        => Composition.AppContainer.Resolve<Services.TeamService>().PublishMarketTemplateAsync(template);

    public Task<(bool Ok, string Msg)> SaveTeamTemplateAsync(DataTemplate template)
        => Composition.AppContainer.Resolve<Services.TeamService>().SaveTeamTemplateAsync(template);

    public Task<List<Services.Team>?> ListTeamsAsync() => Composition.AppContainer.Resolve<Services.TeamService>().ListTeamsAsync();

    public List<(string WindowName, DataDashboardItem Item)> EnumerateDashboardItems()
    {
        var result = new List<(string, DataDashboardItem)>();
        var app = Host;
        if (app == null) return result;
        foreach (var win in app.WindowConfigs.Windows)
        {
            if (win.Panels == null) continue;
            foreach (var panel in win.Panels)
            {
                if (panel.DashboardItems == null || panel.DashboardItems.Count == 0) continue;
                foreach (var item in panel.DashboardItems)
                    result.Add((win.Name, item));
            }
        }
        return result;
    }
}
