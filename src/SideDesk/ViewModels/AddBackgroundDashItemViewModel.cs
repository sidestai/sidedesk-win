using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>
/// 「添加后台数据项」窗口（[UI-2] #72 Stage 4d 第十六批）：选数据模板或自定义（选择器 / API 请求）
/// → 名字 → 变量名 → 浏览器与 Profile 即可生效（不进面板，仅后台轮询）。
/// <para>
/// 整改前这是 <c>SettingsWindow.xaml.cs</c> 的 <c>AddBackgroundDashItem_Click</c>（约 250 行命令式窗口：
/// 模板预填、显隐联动、变量名唯一性（本地 + 后端）、重复数据源拦截）。
/// 现在窗口壳在 <c>Views/AddBackgroundDashItemWindow.xaml</c>，逻辑在本 VM。
/// </para>
/// </summary>
public sealed class AddBackgroundDashItemViewModel : ViewModelBase
{
    private readonly Services.IMyDataSeam _seam;
    private List<DataTemplate> _templates = new();
    private List<Services.BrowserOption> _browsers = new();
    private string? _pendingTeamId;

    public AddBackgroundDashItemViewModel(Services.IMyDataSeam? seam = null)
    {
        _seam = seam ?? new Services.MyDataSeam();

        // 数据模板（URL / 选择器 / 刷新间隔由模板提供；选「无模板」则手动配置）
        TemplateOptions.Add(new OptionItem(Lang.T("settings.noTemplate"), ""));
        _templates = _seam.LoadTemplates();
        foreach (var t in _templates)
            TemplateOptions.Add(new OptionItem(
                string.IsNullOrEmpty(t.DisplayTag) ? t.Name : $"{t.Name}  [{t.DisplayTag}]", t.Id));

        ModeOptions.Add(new OptionItem(Lang.T("settings.pageSelector"), "SEL"));
        ModeOptions.Add(new OptionItem(Lang.T("common.apiRequest"), "API"));

        SelectorTypeOptions.Add(new OptionItem("XPath", "xpath"));
        SelectorTypeOptions.Add(new OptionItem(Lang.T("settings.cssSelector"), "css"));
        SelectorTypeOptions.Add(new OptionItem(Lang.T("settings.regularExpression"), "regex"));
        SelectorTypeOptions.Add(new OptionItem(Lang.T("settings.jsScript"), "js"));

        MethodOptions.Add(new OptionItem("GET", "GET"));
        MethodOptions.Add(new OptionItem("POST", "POST"));

        TeamOptions.Add(new OptionItem(Lang.T("common.personal"), ""));

        // 浏览器（默认浏览器 + 已登记浏览器，Profile 联动）
        BrowserOptions.Add(new OptionItem(Lang.T("common.defaultBrowser"), ""));
        _browsers = _seam.LoadBrowsers();
        foreach (var b in _browsers)
            BrowserOptions.Add(new OptionItem(b.Name, b.Id));

        OkCommand = new AsyncRelayCommand(SaveAsync);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());

        _ = InitializeAsync();
        ApplyTemplate();
        SyncVisibility();
    }

    /// <summary>窗口标题</summary>
    public string TitleText => Lang.T("settings.addBackgroundDataItem");

    // ==================== 注入的宿主能力（由窗口 code-behind 接线） ====================

    /// <summary>提示框（第三参为 true 时是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>添加成功（窗口据此关闭并返回 true）</summary>
    public event Action? Saved;

    /// <summary>取消（窗口据此关闭）</summary>
    public event Action? Cancelled;

    // ==================== 模板与获取方式 ====================

    /// <summary>数据模板下拉（首项「无模板」Tag 为空串）</summary>
    public ObservableCollection<OptionItem> TemplateOptions { get; } = new();

    private int _selectedTemplateIndex;
    /// <summary>数据模板索引（切换即预填名称 / 团队 / 浏览器并联动显隐）</summary>
    public int SelectedTemplateIndex
    {
        get => _selectedTemplateIndex;
        set
        {
            if (!SetProperty(ref _selectedTemplateIndex, value)) return;
            ApplyTemplate();
            SyncVisibility();
        }
    }

    /// <summary>获取方式下拉（页面选择器 / API 请求）</summary>
    public ObservableCollection<OptionItem> ModeOptions { get; } = new();

    private int _selectedModeIndex;
    /// <summary>获取方式索引（切换即联动显隐）</summary>
    public int SelectedModeIndex
    {
        get => _selectedModeIndex;
        set
        {
            if (!SetProperty(ref _selectedModeIndex, value)) return;
            SyncVisibility();
        }
    }

    /// <summary>选择器类型下拉</summary>
    public ObservableCollection<OptionItem> SelectorTypeOptions { get; } = new();

    private int _selectedSelectorTypeIndex;
    public int SelectedSelectorTypeIndex
    {
        get => _selectedSelectorTypeIndex;
        set => SetProperty(ref _selectedSelectorTypeIndex, value);
    }

    /// <summary>请求方法下拉（GET / POST）</summary>
    public ObservableCollection<OptionItem> MethodOptions { get; } = new();

    private int _selectedMethodIndex;
    /// <summary>请求方法索引（切换即联动 POST 正文显隐）</summary>
    public int SelectedMethodIndex
    {
        get => _selectedMethodIndex;
        set
        {
            if (!SetProperty(ref _selectedMethodIndex, value)) return;
            SyncVisibility();
        }
    }

    // ==================== 各项输入 ====================

    private string _urlText = "";
    /// <summary>目标网址 / 请求 URL</summary>
    public string UrlText
    {
        get => _urlText;
        set => SetProperty(ref _urlText, value);
    }

    private string _selectorText = "";
    /// <summary>选择器内容</summary>
    public string SelectorText
    {
        get => _selectorText;
        set => SetProperty(ref _selectorText, value);
    }

    private string _postBodyText = "";
    /// <summary>POST 请求内容</summary>
    public string PostBodyText
    {
        get => _postBodyText;
        set => SetProperty(ref _postBodyText, value);
    }

    private string _extractText = "";
    /// <summary>response 提取（JSON 路径）</summary>
    public string ExtractText
    {
        get => _extractText;
        set => SetProperty(ref _extractText, value);
    }

    private string _intervalText = "60";
    /// <summary>刷新间隔秒数（解析失败或低于 5 秒回退 60）</summary>
    public string IntervalText
    {
        get => _intervalText;
        set => SetProperty(ref _intervalText, value);
    }

    private string _nameText = "";
    /// <summary>数据项名称</summary>
    public string NameText
    {
        get => _nameText;
        set => SetProperty(ref _nameText, value);
    }

    private string _varKeyText = "";
    /// <summary>变量名（作用域内唯一）</summary>
    public string VarKeyText
    {
        get => _varKeyText;
        set => SetProperty(ref _varKeyText, value);
    }

    // ==================== 团队 / 浏览器 / Profile ====================

    /// <summary>所属团队下拉（首项「个人」）</summary>
    public ObservableCollection<OptionItem> TeamOptions { get; } = new();

    private int _selectedTeamIndex;
    /// <summary>所属团队索引（决定变量名唯一性作用域）</summary>
    public int SelectedTeamIndex
    {
        get => _selectedTeamIndex;
        set => SetProperty(ref _selectedTeamIndex, value);
    }

    /// <summary>浏览器下拉（首项「默认浏览器」）</summary>
    public ObservableCollection<OptionItem> BrowserOptions { get; } = new();

    private int _selectedBrowserIndex;
    /// <summary>浏览器索引（切换即刷新 Profile 列表）</summary>
    public int SelectedBrowserIndex
    {
        get => _selectedBrowserIndex;
        set
        {
            if (!SetProperty(ref _selectedBrowserIndex, value)) return;
            RefreshProfiles();
        }
    }

    /// <summary>Profile 下拉</summary>
    public ObservableCollection<OptionItem> ProfileOptions { get; } = new();

    private int _selectedProfileIndex = -1;
    /// <summary>Profile 索引（无 Profile 时为 -1）</summary>
    public int SelectedProfileIndex
    {
        get => _selectedProfileIndex;
        set => SetProperty(ref _selectedProfileIndex, value);
    }

    // ==================== 显隐（自定义区 / 选择器 / API 相关各行） ====================

    private bool _customPanelVisible;
    /// <summary>自定义配置区可见（未选模板时）</summary>
    public bool CustomPanelVisible
    {
        get => _customPanelVisible;
        private set => SetProperty(ref _customPanelVisible, value);
    }

    private bool _selectorVisible;
    /// <summary>选择器相关行可见（自定义且非 API）</summary>
    public bool SelectorVisible
    {
        get => _selectorVisible;
        private set => SetProperty(ref _selectorVisible, value);
    }

    private bool _apiMethodVisible;
    /// <summary>请求方法行可见（API 模式）</summary>
    public bool ApiMethodVisible
    {
        get => _apiMethodVisible;
        private set => SetProperty(ref _apiMethodVisible, value);
    }

    private bool _postBodyVisible;
    /// <summary>POST 正文行可见（API 且 POST）</summary>
    public bool PostBodyVisible
    {
        get => _postBodyVisible;
        private set => SetProperty(ref _postBodyVisible, value);
    }

    private bool _extractVisible;
    /// <summary>response 提取行可见（API 模式）</summary>
    public bool ExtractVisible
    {
        get => _extractVisible;
        private set => SetProperty(ref _extractVisible, value);
    }

    private bool _browserVisible = true;
    /// <summary>浏览器与 Profile 行可见（非 API 模式）</summary>
    public bool BrowserVisible
    {
        get => _browserVisible;
        private set => SetProperty(ref _browserVisible, value);
    }

    // ==================== 命令 ====================

    /// <summary>确定（校验通过即添加并关闭）</summary>
    public AsyncRelayCommand OkCommand { get; }

    /// <summary>取消</summary>
    public RelayCommand CancelCommand { get; }

    // ==================== 加载 ====================

    /// <summary>加载团队列表（异步；后台数据项对话框只跑一次）</summary>
    public async Task InitializeAsync()
    {
        try
        {
            var teams = await _seam.LoadTeamsAsync();
            if (teams == null) return;
            _suppressTeamRestore = true;
            foreach (var t in teams)
                TeamOptions.Add(new OptionItem(t.Name, t.Id));
            _suppressTeamRestore = false;
            // 模板切换发生在团队加载完之前时，这里把待恢复的团队选中补上
            RestorePendingTeam();
        }
        catch
        {
            // 团队列表拉取失败不阻断添加（与整改前一致）
        }
    }

    private bool _suppressTeamRestore;

    /// <summary>选中模板时预填名称、模板归属团队与模板默认浏览器 / Profile</summary>
    private void ApplyTemplate()
    {
        string? tplId = SelectedTemplateIndex > 0 && SelectedTemplateIndex < TemplateOptions.Count
            ? TemplateOptions[SelectedTemplateIndex].Tag : null;
        if (string.IsNullOrEmpty(tplId)) return;

        var tpl = _templates.FirstOrDefault(t => t.Id == tplId);
        if (tpl == null) return;

        NameText = tpl.Name;
        _pendingTeamId = tpl.TeamId;
        RestorePendingTeam();

        // 预填模板默认浏览器（模板未指定则回到「默认浏览器」）
        for (int i = 0; i < BrowserOptions.Count; i++)
        {
            bool match = tpl.DefaultBrowserId == null
                ? string.IsNullOrEmpty(BrowserOptions[i].Tag)
                : BrowserOptions[i].Tag == tpl.DefaultBrowserId;
            if (match)
            {
                SelectedBrowserIndex = i;
                break;
            }
        }
        RefreshProfiles();

        if (!string.IsNullOrEmpty(tpl.DefaultProfileId))
        {
            for (int i = 0; i < ProfileOptions.Count; i++)
            {
                if (ProfileOptions[i].Tag == tpl.DefaultProfileId) { SelectedProfileIndex = i; break; }
            }
        }
    }

    private void RestorePendingTeam()
    {
        if (_suppressTeamRestore || _pendingTeamId == null) return;
        for (int i = 1; i < TeamOptions.Count; i++)
        {
            if (TeamOptions[i].Tag == _pendingTeamId) { SelectedTeamIndex = i; return; }
        }
    }

    /// <summary>按当前浏览器刷新 Profile 列表</summary>
    public void RefreshProfiles()
    {
        ProfileOptions.Clear();
        string? browserId = SelectedBrowserIndex > 0 && SelectedBrowserIndex < BrowserOptions.Count
            ? NonEmpty(BrowserOptions[SelectedBrowserIndex].Tag) : null;
        var browser = browserId == null ? null : _browsers.FirstOrDefault(b => b.Id == browserId);
        if (browser != null)
        {
            foreach (var p in browser.Profiles)
                ProfileOptions.Add(new OptionItem(p.Name, p.Id));
        }
        SelectedProfileIndex = ProfileOptions.Count > 0 ? 0 : -1;
    }

    /// <summary>按当前选择同步各输入区显隐（API 模式不需要浏览器 / Profile）</summary>
    public void SyncVisibility()
    {
        bool isCustom = SelectedTemplateIndex >= 0 && SelectedTemplateIndex < TemplateOptions.Count
            && string.IsNullOrEmpty(TemplateOptions[SelectedTemplateIndex].Tag);
        bool isApi = isCustom && CurrentModeTag == "API";
        bool isPost = CurrentMethodTag == "POST";

        CustomPanelVisible = isCustom;
        SelectorVisible = isCustom && !isApi;
        ApiMethodVisible = isApi;
        PostBodyVisible = isApi && isPost;
        ExtractVisible = isApi;
        BrowserVisible = !isApi;
    }

    private string CurrentModeTag => SelectedModeIndex >= 0 && SelectedModeIndex < ModeOptions.Count
        ? ModeOptions[SelectedModeIndex].Tag : "SEL";

    private string CurrentMethodTag => SelectedMethodIndex >= 0 && SelectedMethodIndex < MethodOptions.Count
        ? MethodOptions[SelectedMethodIndex].Tag : "GET";

    // ==================== 保存 ====================

    /// <summary>校验并添加后台数据项（模板/网址必填、名称与变量名必填、变量名唯一、数据源不重复）</summary>
    public async Task SaveAsync()
    {
        string? tplId = SelectedTemplateIndex > 0 && SelectedTemplateIndex < TemplateOptions.Count
            ? NonEmpty(TemplateOptions[SelectedTemplateIndex].Tag) : null;
        DataTemplate? tpl = null;
        if (tplId != null)
        {
            tpl = _templates.FirstOrDefault(t => t.Id == tplId);
            if (tpl == null)
            {
                Alert(Lang.T("settings.pleaseSelectAData"), Lang.T("common.notice"), true);
                return;
            }
        }
        else
        {
            bool isApi = CurrentModeTag == "API";
            if (string.IsNullOrWhiteSpace(UrlText))
            {
                Alert(Lang.T("settings.enterRequestUrl"), Lang.T("common.notice"), true);
                return;
            }
            if (!isApi && string.IsNullOrWhiteSpace(SelectorText))
            {
                Alert(Lang.T("settings.pleaseEnterASelector"), Lang.T("common.notice"), true);
                return;
            }
        }

        string name = (NameText ?? "").Trim();
        if (string.IsNullOrEmpty(name))
        {
            Alert(Lang.T("settings.pleaseEnterAName"), Lang.T("common.notice"), true);
            return;
        }
        string varKey = (VarKeyText ?? "").Trim();
        if (string.IsNullOrEmpty(varKey))
        {
            Alert(Lang.T("settings.pleaseEnterAVariable"), Lang.T("common.notice"), true);
            return;
        }

        // 变量作用域：团队下拉选中团队则为团队内唯一，否则个人内唯一
        string? teamId = SelectedTeamIndex > 0 && SelectedTeamIndex < TeamOptions.Count
            ? NonEmpty(TeamOptions[SelectedTeamIndex].Tag) : null;
        string? teamName = SelectedTeamIndex > 0 && SelectedTeamIndex < TeamOptions.Count
            ? TeamOptions[SelectedTeamIndex].Label : null;

        if (_seam.IsVarKeyDuplicateLocally(varKey, teamId, null) || !await _seam.CheckVarKeyAsync(varKey, teamId))
        {
            Alert(Lang.TF("settings.variableNameAlreadyExists", varKey), Lang.T("common.notice"), true);
            return;
        }

        var item = new DataDashboardItem
        {
            Label = name,
            TeamId = teamId,
            TeamName = teamId == null ? null : teamName,
            VarKey = varKey,
            Value = "--",
        };

        if (tpl != null)
        {
            item.TemplateId = tpl.Id;
            item.TargetUrl = tpl.TargetUrl;
            item.Selector = tpl.Selector;
            item.SelectorType = tpl.SelectorType;
            item.RefreshIntervalSeconds = tpl.RefreshIntervalSeconds > 0 ? tpl.RefreshIntervalSeconds : 60;
            item.BrowserId = SelectedBrowserIndex > 0 && SelectedBrowserIndex < BrowserOptions.Count
                ? NonEmpty(BrowserOptions[SelectedBrowserIndex].Tag) : null;
            item.ProfileId = SelectedProfileIndex >= 0 && SelectedProfileIndex < ProfileOptions.Count
                ? NonEmpty(ProfileOptions[SelectedProfileIndex].Tag) : null;
        }
        else
        {
            bool isApi = CurrentModeTag == "API";
            item.TemplateId = "";
            item.TargetUrl = (UrlText ?? "").Trim();
            if (isApi)
            {
                item.Selector = "";
                item.ApiMethod = CurrentMethodTag;
                item.ApiBody = (PostBodyText ?? "").Trim();
                item.ResponseExtract = (ExtractText ?? "").Trim();
                item.BrowserId = null;
                item.ProfileId = null;
            }
            else
            {
                item.Selector = (SelectorText ?? "").Trim();
                item.SelectorType = SelectedSelectorTypeIndex >= 0 && SelectedSelectorTypeIndex < SelectorTypeOptions.Count
                    ? SelectorTypeOptions[SelectedSelectorTypeIndex].Tag : "";
                item.BrowserId = SelectedBrowserIndex > 0 && SelectedBrowserIndex < BrowserOptions.Count
                    ? NonEmpty(BrowserOptions[SelectedBrowserIndex].Tag) : null;
                item.ProfileId = SelectedProfileIndex >= 0 && SelectedProfileIndex < ProfileOptions.Count
                    ? NonEmpty(ProfileOptions[SelectedProfileIndex].Tag) : null;
            }
            item.RefreshIntervalSeconds = int.TryParse((IntervalText ?? "").Trim(), out int secs) && secs >= 5 ? secs : 60;
        }

        // 重复添加拦截：同一数据源（同模板 / 同网址+选择器+提取，且同浏览器+Profile）已存在则拒绝；浏览器或 Profile 不一致则放行
        if (_seam.IsDuplicateDashboardSource(item))
        {
            Alert(Lang.T("settings.dashboardSourceAlreadyAdded"), Lang.T("common.notice"), true);
            return;
        }

        _seam.AddBackgroundDashboardItem(item);
        Saved?.Invoke();
    }

    private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
