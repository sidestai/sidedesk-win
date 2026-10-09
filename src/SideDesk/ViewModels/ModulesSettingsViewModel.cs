using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-数据看板页（[UI-2] #72 Stage 4d 第十二批）：数据连接方式（浏览器扩展 / CDP）、
/// 扩展状态与更新、CDP 端口与连接自检、数据模板列表（自建 / 市场 / 团队）与市场入口。
/// <para>
/// 整改前这些控件的处理器与列表构建散在 <c>SettingsWindow.xaml.cs</c> 的「数据看板 - 数据模版管理」区
/// （约 1100 行，含命令式建模板行 UI），初值由 <c>RefreshModulesPage()</c> 填充，
/// 模板列表靠 <c>templateListPanel.Children.Add(...)</c> 逐行拼，零测试覆盖。
/// 现在：设置与服务调用经 <see cref="Services.IModulesSeam"/> 注入替身；连接方式选择对话框、
/// 模板编辑器窗口、CDP 结果窗、市场入口、帮助链接、确认与提示框经属性注入，VM 不碰 WPF 与磁盘。
/// </para>
/// <para>
/// 有意差异：① 数据模式帮助按钮与模板删除按钮的 emoji 图标（❓ / ✕）改为 SVG Path（红线 10）；
/// ② 模板行的来源标签颜色由行的两个布尔（团队 / 市场）驱动，而非命令式 SetResourceReference。
/// </para>
/// </summary>
public sealed class ModulesSettingsViewModel : ViewModelBase
{
    private readonly Services.IModulesSeam _seam;

    public ModulesSettingsViewModel(Services.IModulesSeam? seam = null)
    {
        _seam = seam ?? new Services.ModulesSeam();

        OpenDataModeHelpCommand = new AsyncRelayCommand(OpenDataModeHelpAsync);
        UpdateExtensionCommand = new AsyncRelayCommand(UpdateExtensionAsync);
        TestCdpConnectionCommand = new AsyncRelayCommand(TestCdpConnectionAsync);
        ApplyCdpPortCommand = new RelayCommand(ApplyCdpPort);
        RefreshTemplatesCommand = new AsyncRelayCommand(RefreshTemplatesAsync);
        AddTemplateCommand = new AsyncRelayCommand(AddTemplateAsync);
        ImportFromDashboardCommand = new AsyncRelayCommand(ImportFromDashboardAsync);
        OpenMarketCommand = new RelayCommand(() => OpenMarket?.Invoke());
        PublishTemplateCommand = new AsyncRelayCommand(p => PublishTemplateAsync(p as TemplateRowViewModel));
        RemoveTemplateCommand = new AsyncRelayCommand(p => RemoveTemplateAsync(p as TemplateRowViewModel));

        RefreshModeSettings();
    }

    // ==================== 注入的宿主能力（由页面 code-behind 接线） ====================

    /// <summary>确认框：返回 true 表示用户确认</summary>
    public Func<string, string, bool> Confirm { get; set; } = (msg, title) => true;

    /// <summary>提示框（第三参为 true 时语义上是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>弹出连接方式选择对话框，返回 "extension" / "cdp"（用户取消返回 null）</summary>
    public Func<string?> PickDataMode { get; set; } = () => null;

    /// <summary>打开「新建数据模板」编辑器窗口，返回是否保存成功</summary>
    public Func<Task<bool>> EditTemplateAsync { get; set; } = () => Task.FromResult(false);

    /// <summary>显示 CDP 连接自检结果窗（标题 + 正文）</summary>
    public Action<string, string> ShowCdpResult { get; set; } = (title, text) => { };

    /// <summary>打开数据模板市场（web 市场窗口）</summary>
    public Action? OpenMarket { get; set; }

    /// <summary>打开在线帮助链接</summary>
    public Action? OpenHelp { get; set; }

    // ==================== 数据连接方式 ====================

    private bool _suppress;

    private bool _isExtensionMode;
    /// <summary>连接方式：浏览器扩展模式（默认）</summary>
    public bool IsExtensionMode
    {
        get => _isExtensionMode;
        set
        {
            if (!SetProperty(ref _isExtensionMode, value) || _suppress || !value) return;
            OnModeChanged("extension");
        }
    }

    private bool _isCdpMode;
    /// <summary>连接方式：CDP 连接模式</summary>
    public bool IsCdpMode
    {
        get => _isCdpMode;
        set
        {
            if (!SetProperty(ref _isCdpMode, value) || _suppress || !value) return;
            OnModeChanged("cdp");
        }
    }

    private bool _cdpSectionVisible;
    /// <summary>CDP 端口与隐藏浏览器配置区可见（仅 CDP 模式）</summary>
    public bool CdpSectionVisible
    {
        get => _cdpSectionVisible;
        private set => SetProperty(ref _cdpSectionVisible, value);
    }

    private bool _cdpTestVisible;
    /// <summary>「测试连接」按钮可见（仅 CDP 模式）</summary>
    public bool CdpTestVisible
    {
        get => _cdpTestVisible;
        private set => SetProperty(ref _cdpTestVisible, value);
    }

    private string _cdpPortText = "9222";
    /// <summary>CDP 调试端口输入文本（失焦或回车提交）</summary>
    public string CdpPortText
    {
        get => _cdpPortText;
        set => SetProperty(ref _cdpPortText, value);
    }

    private int _hiddenBrowserIndex;
    /// <summary>隐藏浏览器启动模式下拉索引：0 无头模式 / 1 隐藏窗口</summary>
    public int HiddenBrowserIndex
    {
        get => _hiddenBrowserIndex;
        set
        {
            if (!SetProperty(ref _hiddenBrowserIndex, value) || _suppress) return;
            _seam.HiddenBrowserMode = value == 1 ? "hidden" : "headless";
            _seam.Save();
        }
    }

    private bool _autoLaunchHiddenBrowser;
    /// <summary>自动拉起隐藏浏览器（找不到匹配 tab 时；此前有运行时效果但无 UI，#439 补齐）</summary>
    public bool AutoLaunchHiddenBrowser
    {
        get => _autoLaunchHiddenBrowser;
        set
        {
            if (!SetProperty(ref _autoLaunchHiddenBrowser, value) || _suppress) return;
            _seam.EnableAutoLaunchHiddenBrowser = value;
            _seam.Save();
        }
    }

    private string _extensionStatusText = "";
    /// <summary>扩展安装状态文本（版本号 / 未安装）</summary>
    public string ExtensionStatusText
    {
        get => _extensionStatusText;
        private set => SetProperty(ref _extensionStatusText, value);
    }

    private bool _updateExtensionEnabled = true;
    /// <summary>「更新插件」按钮可用（更新期间禁用）</summary>
    public bool UpdateExtensionEnabled
    {
        get => _updateExtensionEnabled;
        private set => SetProperty(ref _updateExtensionEnabled, value);
    }

    // ==================== 数据模板列表 ====================

    /// <summary>本地与团队模板行</summary>
    public ObservableCollection<TemplateRowViewModel> Templates { get; } = new();

    private bool _hasTemplates;
    /// <summary>是否有模板（决定空态提示与列表的显隐）</summary>
    public bool HasTemplates
    {
        get => _hasTemplates;
        private set => SetProperty(ref _hasTemplates, value);
    }

    // ==================== 命令 ====================

    /// <summary>点击 ❓→ 弹出连接方式选择对话框</summary>
    public AsyncRelayCommand OpenDataModeHelpCommand { get; }

    /// <summary>检查安装状态 → 下载解压 → 注册浏览器</summary>
    public AsyncRelayCommand UpdateExtensionCommand { get; }

    /// <summary>测试 CDP 连接（列出浏览器标签页）</summary>
    public AsyncRelayCommand TestCdpConnectionCommand { get; }

    /// <summary>提交 CDP 端口</summary>
    public RelayCommand ApplyCdpPortCommand { get; }

    /// <summary>刷新模板列表</summary>
    public AsyncRelayCommand RefreshTemplatesCommand { get; }

    /// <summary>新建数据模板（打开编辑器窗口）</summary>
    public AsyncRelayCommand AddTemplateCommand { get; }

    /// <summary>从已有数据看板项导入为模板</summary>
    public AsyncRelayCommand ImportFromDashboardCommand { get; }

    /// <summary>打开数据模板市场</summary>
    public RelayCommand OpenMarketCommand { get; }

    /// <summary>把某条自建模板上传/更新到公共市场（参数为行 VM）</summary>
    public AsyncRelayCommand PublishTemplateCommand { get; }

    /// <summary>删除某条模板（参数为行 VM）</summary>
    public AsyncRelayCommand RemoveTemplateCommand { get; }

    // ==================== 加载 ====================

    /// <summary>切换到本页时调用：重读连接方式并刷新模板列表</summary>
    public void OnPageShown()
    {
        RefreshModeSettings();
        _ = RefreshTemplatesAsync();
    }

    /// <summary>外部数据变更（如 Chrome 扩展经 WS 添加看板）后刷新模板列表（宿主 RefreshDashboardViews 调用）</summary>
    public Task RefreshTemplatesFromExternal() => RefreshTemplatesAsync();

    /// <summary>按当前设置重读连接方式各控件（等价于整改前的 RefreshModulesPage 前半段）</summary>
    public void RefreshModeSettings()
    {
        var mode = _seam.DataConnectionMode;

        _suppress = true;
        IsExtensionMode = mode != "cdp";
        IsCdpMode = mode == "cdp";
        HiddenBrowserIndex = _seam.HiddenBrowserMode == "hidden" ? 1 : 0;
        AutoLaunchHiddenBrowser = _seam.EnableAutoLaunchHiddenBrowser;
        _suppress = false;

        CdpSectionVisible = mode == "cdp";
        CdpTestVisible = mode == "cdp";
        CdpPortText = _seam.CdpDebugPort.ToString();

        RefreshExtensionStatus();
    }

    /// <summary>模式切换（用户手动选择或帮助对话框确认后触发）</summary>
    private void OnModeChanged(string mode)
    {
        // 护栏外的切换即用户手动选择：记录已选择，后续添加数据看板不再弹选择对话框
        if (!_suppress)
        {
            _seam.DataConnectionModeChosen = true;
            _seam.Save();
        }
        _seam.DataConnectionMode = mode;
        _seam.Save();

        CdpSectionVisible = mode == "cdp";
        CdpTestVisible = mode == "cdp";

        // WS 服务始终保持运行：插件市场 / 插件编辑器依赖 19191 桥，
        // 切换 CDP 模式只是不再依赖浏览器扩展，不能停掉 WS
        _seam.EnsureWebSocketServerRunning();

        // 切到插件模式：把数据任务清单推给已连接扩展（页面加载/刷新时扩展按清单取数推送）
        if (mode == "extension")
            _seam.PushTasksToExtensions();

        // 模式切换时同步插件状态：切到 CDP 则卸载插件，切到插件模式则自动安装
        if (mode == "cdp" && _seam.ExtensionInstalled)
        {
            _seam.UninstallExtension();
            RefreshExtensionStatus();
        }
        else if (mode == "extension" && !_seam.ExtensionInstalled)
        {
            _ = InstallExtensionAsync();
        }
    }

    /// <summary>点击帮助按钮：弹出连接方式选择对话框，确认即视为明确选择</summary>
    public async Task OpenDataModeHelpAsync()
    {
        await Task.CompletedTask;
        string? mode = PickDataMode();
        if (mode == null) return;

        // 确认对话框本身即明确选择（模式不变时同步 RadioButton 不会触发切换）
        _seam.DataConnectionModeChosen = true;
        _seam.Save();
        if (mode == "cdp") IsCdpMode = true;
        else IsExtensionMode = true;
    }

    /// <summary>刷新扩展安装状态显示</summary>
    public void RefreshExtensionStatus()
    {
        if (_seam.ExtensionInstalled)
        {
            var ver = _seam.ExtensionVersion ?? "";
            ExtensionStatusText = string.IsNullOrEmpty(ver) ? "" : $"v{ver}";
        }
        else
        {
            ExtensionStatusText = Lang.T("settings.extensionNotInstalled");
        }
    }

    private async Task InstallExtensionAsync()
    {
        await _seam.UpdateExtensionAsync();
        RefreshExtensionStatus();
    }

    /// <summary>更新插件按钮：检查安装状态 → 下载解压 → 注册浏览器</summary>
    public async Task UpdateExtensionAsync()
    {
        UpdateExtensionEnabled = false;
        ExtensionStatusText = Lang.T("settings.extensionChecking");
        bool wasInstalled = _seam.ExtensionInstalled;
        try
        {
            await _seam.UpdateExtensionAsync();
            if (_seam.ExtensionInstalled)
            {
                var ver = _seam.ExtensionVersion ?? "";
                ExtensionStatusText = wasInstalled
                    ? Lang.TF("settings.extensionAlreadyLatest", ver)
                    : Lang.TF("settings.extensionInstallSuccess", ver);
            }
            else
            {
                ExtensionStatusText = Lang.TF("settings.extensionUpdateFailed", Lang.T("settings.extensionNotInstalled"));
            }
        }
        catch (Exception ex)
        {
            ExtensionStatusText = Lang.TF("settings.extensionUpdateFailed", ex.Message);
        }
        finally
        {
            UpdateExtensionEnabled = true;
        }
    }

    /// <summary>提交 CDP 端口：合法则落盘，非法回退当前值</summary>
    public void ApplyCdpPort()
    {
        if (int.TryParse((CdpPortText ?? "").Trim(), out int port) && port > 0 && port <= 65535)
        {
            _seam.CdpDebugPort = port;
            _seam.Save();
        }
        else
        {
            CdpPortText = _seam.CdpDebugPort.ToString();
        }
    }

    /// <summary>测试 CDP 连接并把结果交给页面弹窗</summary>
    public async Task TestCdpConnectionAsync()
    {
        int port = _seam.CdpDebugPort;
        if (int.TryParse((CdpPortText ?? "").Trim(), out int p) && p > 0) port = p;

        string text = await _seam.TestCdpConnectionAsync(port);
        ShowCdpResult(Lang.T("settings.cdpConnectionTest"), text);
    }

    // ==================== 模板列表 ====================

    /// <summary>刷新「我的数据模板」：本地创建的（个人 + 团队）+ 后端拉取的团队其他成员模板</summary>
    public async Task RefreshTemplatesAsync()
    {
        var list = _seam.LoadUserTemplates();

        // 团队模板：按团队从后端拉取，补充本地未保存的（其他成员创建）
        foreach (var remote in await _seam.LoadTeamTemplatesAsync())
        {
            if (list.Any(t => t.Id == remote.Id && t.TeamId == remote.TeamId)) continue;
            list.Add(remote);
        }

        Templates.Clear();
        foreach (var tpl in list)
            Templates.Add(new TemplateRowViewModel(tpl));
        HasTemplates = Templates.Count > 0;
    }

    /// <summary>把自建模板上传到公共市场（当前免费无审核）；成功后标记并落盘，按钮切换为「更新到市场」</summary>
    public async Task PublishTemplateAsync(TemplateRowViewModel? row)
    {
        if (row == null) return;
        if (!Confirm(Lang.T("data.tplUploadMarketConfirm"), Lang.T("common.confirm"))) return;

        var (ok, msg) = await _seam.PublishMarketTemplateAsync(row.Model);
        if (ok)
        {
            row.Model.MarketPublished = true;
            try { _seam.SaveUserTemplate(row.Model); }
            catch (Exception ex) { RuntimeLog.Debug($"[Market] failed to persist MarketPublished flag: {ex.Message}"); }
            Alert(Lang.T("data.tplUploadedToMarket"), Lang.T("common.notice"), false);
            row.RefreshState();
        }
        else
        {
            Alert(Lang.TF("data.tplUploadMarketFailed",
                string.IsNullOrEmpty(msg) ? Lang.T("common.networkError") : msg), Lang.T("common.notice"), true);
        }
        await RefreshTemplatesAsync();
    }

    /// <summary>删除模板：本地移除 + 记黑名单；团队模板另同步删后端</summary>
    public async Task RemoveTemplateAsync(TemplateRowViewModel? row)
    {
        if (row == null) return;
        if (!Confirm(Lang.T("settings.deleteThisTemplate"), Lang.T("common.confirm"))) return;

        _seam.RemoveFromUserTemplateFile(row.Id);

        // 内置模板不在 user-templates.json 中，通过黑名单持久化删除；用户模板入黑名单也无害
        _seam.MarkTemplateDeleted(row.Id);

        // 团队模板：同步删除后端记录（本地已删除，后端失败仅提示不阻断）
        if (!string.IsNullOrEmpty(row.TeamId))
        {
            var (ok, msg) = await _seam.DeleteTeamTemplateAsync(row.TeamId!, row.Id);
            if (!ok)
                Alert(Lang.TF("data.templateDeletedTeamFailed",
                    string.IsNullOrEmpty(msg) ? Lang.T("common.networkError") : msg), Lang.T("common.notice"), true);
        }

        await RefreshTemplatesAsync();
    }

    /// <summary>从已有数据看板项导入为模板（去重：同 URL+Selector 不重复导入）</summary>
    public async Task ImportFromDashboardAsync()
    {
        int imported = 0;
        int teamPublished = 0;
        bool teamPublishFailed = false;

        var existing = _seam.LoadUserTemplates();
        foreach (var (windowName, item) in _seam.EnumerateDashboardItems())
        {
            // 去重：同 URL + Selector 已存在则跳过
            bool exists = existing.Any(t =>
                string.Equals(t.TargetUrl, item.TargetUrl, StringComparison.OrdinalIgnoreCase) &&
                t.Selector == item.Selector);
            if (exists) continue;

            var template = new DataTemplate
            {
                Id = Guid.NewGuid().ToString(),
                Name = item.Label,
                Description = Lang.TF("settings.importFromDashboardNamed", windowName),
                Category = Lang.T("common.custom"),
                TargetUrl = item.TargetUrl,
                Selector = item.Selector,
                SelectorType = item.SelectorType,
                RefreshIntervalSeconds = item.RefreshIntervalSeconds,
                DefaultBrowserId = item.BrowserId,
                DefaultProfileId = item.ProfileId,
                TeamId = item.TeamId,
                TeamName = item.TeamName,
            };
            _seam.SaveUserTemplate(template);
            existing.Add(template);
            imported++;

            // 带团队的看板项：一并发布到团队模板（失败不阻断导入，末尾统一提示）
            if (!string.IsNullOrEmpty(template.TeamId))
            {
                var (ok, _) = await _seam.SaveTeamTemplateAsync(template);
                if (ok) teamPublished++;
                else teamPublishFailed = true;
            }
        }

        if (imported > 0)
        {
            await RefreshTemplatesAsync();
            string tip = Lang.TF("settings.importedDashboardItemsAs", imported);
            if (teamPublished > 0) tip += Lang.TF("data.templatePublishCount", teamPublished);
            if (teamPublishFailed) tip += Lang.T("data.templatePublishPartialFailed");
            Alert(tip, Lang.T("common.importSucceeded"), false);
        }
        else
        {
            Alert(Lang.T("settings.noNewDashboardItems"), Lang.T("common.notice"), false);
        }
    }

    /// <summary>新建模板（打开编辑器窗口，保存成功后刷新列表）</summary>
    public async Task AddTemplateAsync()
    {
        bool saved = await EditTemplateAsync();
        if (saved) await RefreshTemplatesAsync();
    }
}

/// <summary>模板列表的一行：名称 / 来源标签 / 团队名 / 描述 / 状态摘要 / 可上传性</summary>
public sealed class TemplateRowViewModel : ViewModelBase
{
    public TemplateRowViewModel(DataTemplate model)
    {
        Model = model;
        RefreshState();
    }

    /// <summary>底层模板模型（发布 / 删除需要整条）</summary>
    public DataTemplate Model { get; }

    public string Id => Model.Id;

    public string? TeamId => Model.TeamId;

    public string Name => Model.Name;

    /// <summary>来源标签：团队 &gt; 市场 &gt; 自建</summary>
    public string SourceTag { get; private set; } = "";

    /// <summary>来源标签用强调色（团队 / 市场），自建用弱化色</summary>
    public bool SourceIsAccent { get; private set; }

    /// <summary>团队名（非空时显示在名称后）</summary>
    public string TeamName { get; private set; } = "";

    public bool HasTeamName { get; private set; }

    /// <summary>描述行：有分类时前置 [分类]</summary>
    public string DescriptionText { get; private set; } = "";

    /// <summary>状态摘要：目标网址 / 选择器 / 刷新间隔（+ 团队名）</summary>
    public string StatusText { get; private set; } = "";

    /// <summary>是否自建（自建才提供「上传到市场」，市场下载 / 团队模板不显示）</summary>
    public bool IsSelfBuilt { get; private set; }

    /// <summary>上传按钮文案：已上传过显示「更新到市场」</summary>
    public string UploadButtonText { get; private set; } = "";

    /// <summary>按当前模型重算派生显示字段</summary>
    public void RefreshState()
    {
        bool isTeam = !string.IsNullOrEmpty(Model.TeamId);
        bool isMarket = !isTeam && Model.IsMarketSourced;
        IsSelfBuilt = !isTeam && !isMarket;

        SourceTag = isTeam ? Lang.T("common.team") : isMarket ? Lang.T("common.market") : Lang.T("data.tplSourceSelf");
        SourceIsAccent = isTeam || isMarket;
        TeamName = Model.TeamName ?? "";
        HasTeamName = !string.IsNullOrEmpty(TeamName);
        DescriptionText = string.IsNullOrEmpty(Model.Category)
            ? Model.Description
            : $"[{Model.Category}] {Model.Description}";
        StatusText = Lang.TF("settings.itemStatusSelector",
                Model.TargetUrl, Model.Selector, Model.RefreshIntervalSeconds)
            + (string.IsNullOrEmpty(Model.TeamName) ? "" : Lang.TF("crash.contextTeam", Model.TeamName));
        UploadButtonText = Model.MarketPublished
            ? Lang.T("data.tplUpdateToMarket")
            : Lang.T("data.tplUploadToMarket");

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(SourceTag));
        OnPropertyChanged(nameof(SourceIsAccent));
        OnPropertyChanged(nameof(TeamName));
        OnPropertyChanged(nameof(HasTeamName));
        OnPropertyChanged(nameof(DescriptionText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsSelfBuilt));
        OnPropertyChanged(nameof(UploadButtonText));
    }
}
