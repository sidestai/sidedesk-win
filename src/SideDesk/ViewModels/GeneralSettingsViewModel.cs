using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>下拉项（显示名 + 取值），用于语言与 AI 模式两个下拉</summary>
public sealed record OptionItem(string Label, string Tag);

/// <summary>
/// 设置-通用页（[UI-2] #72 Stage 4d 第十三批）：界面语言 / AI 对话模式 / MCP 工具配置 /
/// 软件渲染模式 / 虚拟桌面独立配置 / 停靠配置（每显示器一张卡片）/ AI 推荐提示窗。
/// <para>
/// 整改前这些控件的处理器散在 <c>SettingsWindow.xaml.cs</c> 里，初值由跨全页的
/// <c>LoadCurrentSettings()</c> 填充，停靠配置卡片靠 <c>BuildDockConfigCards</c> +
/// <c>BuildMonitorCard</c> + <c>BuildSideBlock</c> 命令式搭建（约 220 行），零测试覆盖。
/// 现在：设置与服务调用经 <see cref="Services.IGeneralSeam"/> 注入替身；提示框与「语言切换后重建外观页
/// 配色主题下拉」经属性注入，VM 不碰 WPF 与磁盘。
/// </para>
/// <para>
/// 有意差异：停靠卡片由 ItemsControl + DataTemplate 呈现（原为代码逐个 new Border/ComboBox）；
/// 宽度输入仍是「失焦或回车提交」，回车走 KeyBinding、失焦由页面 EventSetter 转交行 VM。
/// </para>
/// </summary>
public sealed class GeneralSettingsViewModel : ViewModelBase
{
    private readonly Services.IGeneralSeam _seam;

    /// <summary>语言下拉的取值（与整改前的 ComboBoxItem Tag 一致）</summary>
    private static readonly string[] LanguageTags =
        { "auto", "zh-CN", "zh-TW", "en", "ja", "ko", "de", "es", "fr", "it", "pl", "ru", "pt-BR", "tr" };

    /// <summary>AI 模式下拉的取值</summary>
    private static readonly string[] AiModeTags = { "client", "web", "auto" };

    public GeneralSettingsViewModel(Services.IGeneralSeam? seam = null)
    {
        _seam = seam ?? new Services.GeneralSeam();

        DownloadMcpCommand = new AsyncRelayCommand(DownloadMcpAsync);

        // 语言项：首项「跟随系统」，其余按语言代码取本地名（与整改前 XAML 里写死的显示名对齐）
        LanguageOptions.Add(new OptionItem(Lang.T("settings.followSystem"), "auto"));
        LanguageOptions.Add(new OptionItem(Lang.T("settings.simplifiedChinese"), "zh-CN"));
        foreach (var (label, tag) in new[]
                 {
                     ("繁體中文", "zh-TW"), ("English", "en"), ("日本語", "ja"), ("한국어", "ko"),
                     ("Deutsch", "de"), ("Español", "es"), ("Français", "fr"), ("Italiano", "it"),
                     ("Polski", "pl"), ("Русский", "ru"), ("Português (Brasil)", "pt-BR"), ("Türkçe", "tr"),
                 })
            LanguageOptions.Add(new OptionItem(label, tag));

        AiModeOptions.Add(new OptionItem(Lang.T("common.local"), "client"));
        AiModeOptions.Add(new OptionItem(Lang.T("common.webVersion"), "web"));
        AiModeOptions.Add(new OptionItem(Lang.T("common.auto"), "auto"));
        Load();
    }

    // ==================== 注入的宿主能力（由页面 code-behind 接线） ====================

    /// <summary>提示框（第三参为 true 时语义上是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>语言切换后重建外观页的配色主题下拉（中文时显示中文译名）</summary>
    public Action? RefreshAppearanceThemes { get; set; }

    // ==================== 界面语言 ====================

    /// <summary>语言下拉项</summary>
    public ObservableCollection<OptionItem> LanguageOptions { get; } = new();

    private int _languageIndex;
    /// <summary>语言下拉索引（切换即落盘、应用语言，并重建外观页配色主题下拉）</summary>
    public int LanguageIndex
    {
        get => _languageIndex;
        set
        {
            if (!SetProperty(ref _languageIndex, value) || _suppress) return;
            if (value < 0 || value >= LanguageOptions.Count) return;
            string tag = LanguageOptions[value].Tag;
            if (_seam.Language == tag) return;
            _seam.Language = tag;
            _seam.Save();
            _seam.ApplyLanguage(tag);
            RefreshAppearanceThemes?.Invoke();
        }
    }

    // ==================== AI 对话模式 ====================

    /// <summary>AI 模式下拉项（本地化 / 网页版 / 自动）</summary>
    public ObservableCollection<OptionItem> AiModeOptions { get; } = new();

    private int _aiModeIndex;
    /// <summary>AI 模式下拉索引（切换即落盘）</summary>
    public int AiModeIndex
    {
        get => _aiModeIndex;
        set
        {
            if (!SetProperty(ref _aiModeIndex, value) || _suppress) return;
            if (value < 0 || value >= AiModeOptions.Count) return;
            _seam.AiChatMode = AiModeOptions[value].Tag;
            _seam.Save();
        }
    }

    // ==================== 三个开关 ====================

    private bool _perVirtualDesktopOn;
    /// <summary>每个虚拟桌面独立配置（虚拟桌面 API 不可用时开启会被拦回）</summary>
    public bool PerVirtualDesktopOn
    {
        get => _perVirtualDesktopOn;
        set
        {
            if (!SetProperty(ref _perVirtualDesktopOn, value) || _suppress) return;
            if (value && !_seam.IsVirtualDesktopAvailable)
            {
                Alert(Lang.T("settings.virtualDesktopUnsupported"), Lang.T("common.notice"), false);
                Revert(nameof(PerVirtualDesktopOn), false);
                return;
            }
            _seam.EnablePerVirtualDesktop = value;
            _seam.Save();
            if (value)
            {
                _selectedDesktop = _seam.CurrentDesktopId;
                LoadDesktops();
            }
            else
            {
                _selectedDesktop = Guid.Empty;
                Services.GeneralSeam.SetSelectedDesktop(Guid.Empty);
                DesktopSelectorVisible = false;
            }
            LoadMonitors();
        }
    }

    private bool _softwareRenderOn;
    /// <summary>软件渲染模式（禁用 GPU 加速，重启后生效）</summary>
    public bool SoftwareRenderOn
    {
        get => _softwareRenderOn;
        set
        {
            if (!SetProperty(ref _softwareRenderOn, value) || _suppress) return;
            _seam.ForceSoftwareRendering = value;
            _seam.Save();
            Alert(Lang.T(value ? "settings.softwareRenderingEnabled" : "settings.softwareRenderingDisabled"),
                Lang.T("common.notice"), false);
        }
    }

    private bool _floatingContextOn;
    /// <summary>显示 AI 推荐提示窗</summary>
    public bool FloatingContextOn
    {
        get => _floatingContextOn;
        set
        {
            if (!SetProperty(ref _floatingContextOn, value) || _suppress) return;
            _seam.FloatingContextEnabled = value;
            _seam.Save();
            _seam.NotifyFloatingContextChanged(value);
        }
    }

    // ==================== 虚拟桌面选择器 ====================

    private bool _desktopSelectorVisible;
    /// <summary>桌面选择器可见（仅开启「每桌面独立配置」且桌面数 &gt; 1）</summary>
    public bool DesktopSelectorVisible
    {
        get => _desktopSelectorVisible;
        private set => SetProperty(ref _desktopSelectorVisible, value);
    }

    /// <summary>桌面下拉项（显示名）</summary>
    public ObservableCollection<string> DesktopOptions { get; } = new();

    private Guid _selectedDesktop = Guid.Empty;

    private int _desktopIndex;
    /// <summary>当前编辑的桌面索引（切换后停靠卡片按新桌面重读）</summary>
    public int DesktopIndex
    {
        get => _desktopIndex;
        set
        {
            if (!SetProperty(ref _desktopIndex, value) || _suppress) return;
            var desktops = _seam.Desktops;
            if (value < 0 || value >= desktops.Count) return;
            _selectedDesktop = desktops[value].Id;
            Services.GeneralSeam.SetSelectedDesktop(_selectedDesktop);
            LoadMonitors();
        }
    }

    // ==================== 停靠配置（每显示器一张卡片） ====================

    /// <summary>显示器停靠卡片</summary>
    public ObservableCollection<MonitorCardViewModel> Monitors { get; } = new();

    // ==================== MCP 工具配置 ====================

    private string _mcpStatusText = "";
    /// <summary>MCP 配置状态文本</summary>
    public string McpStatusText
    {
        get => _mcpStatusText;
        private set => SetProperty(ref _mcpStatusText, value);
    }

    private string _downloadMcpButtonText = "";
    /// <summary>下载按钮文案（下载中显示「下载中…」）</summary>
    public string DownloadMcpButtonText
    {
        get => _downloadMcpButtonText;
        private set => SetProperty(ref _downloadMcpButtonText, value);
    }

    private bool _downloadMcpEnabled = true;
    /// <summary>下载按钮可用</summary>
    public bool DownloadMcpEnabled
    {
        get => _downloadMcpEnabled;
        private set => SetProperty(ref _downloadMcpEnabled, value);
    }

    /// <summary>从服务端下载 MCP 工具配置更新</summary>
    public AsyncRelayCommand DownloadMcpCommand { get; }

    // ==================== 加载 ====================

    private bool _suppress;

    /// <summary>切换到本页时调用：按当前设置重读各控件</summary>
    public void OnPageShown() => Load();

    /// <summary>读取设置填充本页控件（等价于整改前 LoadCurrentSettings 里属于本页的片段）</summary>
    public void Load()
    {
        _suppress = true;
        try
        {
            int langIdx = Array.IndexOf(LanguageTags, _seam.Language);
            LanguageIndex = langIdx >= 0 ? langIdx : 0;

            int aiIdx = Array.IndexOf(AiModeTags, _seam.AiChatMode);
            AiModeIndex = aiIdx >= 0 ? aiIdx : 0;   // 未知取值回退首项「本地化」（与整改前按 Tag 匹配失败取索引 0 一致）

            PerVirtualDesktopOn = _seam.EnablePerVirtualDesktop;
            SoftwareRenderOn = _seam.ForceSoftwareRendering;
            FloatingContextOn = _seam.FloatingContextEnabled;
        }
        finally
        {
            _suppress = false;
        }

        // 虚拟桌面：开启且可用时加载下拉并选中当前桌面
        if (_seam.EnablePerVirtualDesktop && _seam.IsVirtualDesktopAvailable)
        {
            _selectedDesktop = _seam.CurrentDesktopId;
            Services.GeneralSeam.SetSelectedDesktop(_selectedDesktop);
            LoadDesktops();
        }
        else
        {
            DesktopSelectorVisible = false;
        }

        LoadMonitors();
        RefreshMcpStatus();
        DownloadMcpButtonText = Lang.T("settings.downloadUpdate");
    }

    private void LoadDesktops()
    {
        var desktops = _seam.Desktops;
        DesktopOptions.Clear();
        foreach (var d in desktops) DesktopOptions.Add(d.Name);

        _suppress = true;
        int idx = desktops.ToList().FindIndex(d => d.Id == _selectedDesktop);
        DesktopIndex = idx >= 0 ? idx : 0;
        _suppress = false;

        DesktopSelectorVisible = desktops.Count > 1;
    }

    /// <summary>按当前编辑上下文重读全部显示器卡片</summary>
    public void LoadMonitors()
    {
        Monitors.Clear();
        var states = _seam.LoadMonitors();
        bool showHeader = states.Count > 1;
        foreach (var state in states)
            Monitors.Add(new MonitorCardViewModel(state, showHeader, this));
    }

    /// <summary>刷新 MCP 状态文本</summary>
    public void RefreshMcpStatus() => McpStatusText = _seam.McpStatusText();

    /// <summary>下载 MCP 工具配置并按结果提示</summary>
    public async Task DownloadMcpAsync()
    {
        DownloadMcpEnabled = false;
        DownloadMcpButtonText = Lang.T("settings.downloading");
        try
        {
            var (ok, msg) = await _seam.DownloadMcpPresetAsync();
            Alert(msg, Lang.T("system.mcpToolConfig"), !ok);
            RefreshMcpStatus();
        }
        finally
        {
            DownloadMcpEnabled = true;
            DownloadMcpButtonText = Lang.T("settings.downloadUpdate");
        }
    }

    // ==================== 供停靠卡片行回调 ====================

    /// <summary>布局下拉变化：写设置、清临时覆盖、立即应用布局并刷新左右子块可见性</summary>
    internal void OnLayoutChanged(MonitorCardViewModel card, int layoutIndex)
    {
        if (_suppress) return;
        string layout = layoutIndex switch { 1 => "left", 2 => "right", 3 => "both", _ => "none" };
        _seam.ApplyLayout(card.MonitorIndex, layout);
        card.RefreshVisibility();
    }

    /// <summary>提交侧栏宽度（5-500，非法回退当前值）</summary>
    internal void OnPanelWidth(MonitorCardViewModel card, bool left, string text)
    {
        if (_suppress) return;
        var state = CurrentState(card.MonitorIndex);
        int cur = state == null ? 0 : (left ? state.LeftWidth : state.RightWidth);
        if (!int.TryParse((text ?? "").Trim(), out int w) || w < 5 || w > 500)
        {
            card.Side(left).WidthText = cur.ToString();
            return;
        }
        if (w != cur)
            _seam.ApplyPanelWidth(card.MonitorIndex, left, w);
    }

    /// <summary>切换侧栏浮动展开（联动浮动宽度行显隐）</summary>
    internal void OnHoverEnabled(MonitorCardViewModel card, bool left, bool enabled)
    {
        if (_suppress) return;
        _seam.ApplyHoverEnabled(card.MonitorIndex, left, enabled);
    }

    /// <summary>提交浮动展开宽度（100-500，非法回退当前值）</summary>
    internal void OnHoverWidth(MonitorCardViewModel card, bool left, string text)
    {
        if (_suppress) return;
        var state = CurrentState(card.MonitorIndex);
        int cur = state == null ? 0 : (left ? state.LeftHoverWidth : state.RightHoverWidth);
        if (!int.TryParse((text ?? "").Trim(), out int w) || w < 100 || w > 500)
        {
            card.Side(left).HoverWidthText = cur.ToString();
            return;
        }
        if (w != cur)
            _seam.ApplyHoverWidth(card.MonitorIndex, left, w);
    }

    private Services.MonitorDockState? CurrentState(int monitorIndex)
        => _seam.LoadMonitors().FirstOrDefault(m => m.Index == monitorIndex);

    private void Revert(string propertyName, bool value)
    {
        _suppress = true;
        switch (propertyName)
        {
            case nameof(PerVirtualDesktopOn): PerVirtualDesktopOn = value; break;
            case nameof(SoftwareRenderOn): SoftwareRenderOn = value; break;
            case nameof(FloatingContextOn): FloatingContextOn = value; break;
        }
        _suppress = false;
    }
}

/// <summary>一张显示器停靠卡片：标题 + 停靠位置下拉 + 左/右两个侧栏子块</summary>
public sealed class MonitorCardViewModel : ViewModelBase
{
    private readonly GeneralSettingsViewModel _owner;

    public MonitorCardViewModel(Services.MonitorDockState state, bool showHeader, GeneralSettingsViewModel owner)
    {
        _owner = owner;
        MonitorIndex = state.Index;
        HeaderVisible = showHeader;
        Left = new DockSideViewModel(this, isLeft: true, Lang.T("settings.leftPanel"));
        Right = new DockSideViewModel(this, isLeft: false, Lang.T("settings.rightPanel"));
        Apply(state);
    }

    /// <summary>显示器序号（配置读写用）</summary>
    public int MonitorIndex { get; }

    /// <summary>所属页面 VM（侧栏子块回调用）</summary>
    internal GeneralSettingsViewModel Owner => _owner;

    /// <summary>是否显示标题行（多显示器时）</summary>
    public bool HeaderVisible { get; }

    private string _headerText = "";
    /// <summary>标题：显示器 N（主屏）· 分辨率</summary>
    public string HeaderText
    {
        get => _headerText;
        private set => SetProperty(ref _headerText, value);
    }

    private int _layoutIndex;
    /// <summary>停靠位置下拉索引：0 不停靠 / 1 左 / 2 右 / 3 双侧</summary>
    public int LayoutIndex
    {
        get => _layoutIndex;
        set
        {
            if (!SetProperty(ref _layoutIndex, value)) return;
            _owner.OnLayoutChanged(this, value);
        }
    }

    /// <summary>左侧栏子块</summary>
    public DockSideViewModel Left { get; }

    /// <summary>右侧栏子块</summary>
    public DockSideViewModel Right { get; }

    private bool _leftVisible;
    public bool LeftVisible
    {
        get => _leftVisible;
        private set => SetProperty(ref _leftVisible, value);
    }

    private bool _rightVisible;
    public bool RightVisible
    {
        get => _rightVisible;
        private set => SetProperty(ref _rightVisible, value);
    }

    /// <summary>取一侧子块（true = 左）</summary>
    public DockSideViewModel Side(bool left) => left ? Left : Right;

    /// <summary>按状态刷新（构造时与布局切换后调用）</summary>
    public void Apply(Services.MonitorDockState state)
    {
        HeaderText = Lang.TF("settings.monitorLabel", state.Index + 1,
            state.IsPrimary ? Lang.T("window.mainSuffix") : "",
            state.PixelWidth > 0 ? $" · {state.PixelWidth}×{state.PixelHeight}" : "");
        _layoutIndex = state.Layout switch { "left" => 1, "right" => 2, "both" => 3, _ => 0 };
        OnPropertyChanged(nameof(LayoutIndex));
        Left.Apply(state);
        Right.Apply(state);
        RefreshVisibility();
    }

    /// <summary>按当前布局刷新左右子块可见性</summary>
    public void RefreshVisibility()
    {
        LeftVisible = _layoutIndex is 1 or 3;
        RightVisible = _layoutIndex is 2 or 3;
    }
}

/// <summary>一个侧栏子块（左侧或右侧）：宽度 + 浮动展开开关 + 浮动展开宽度</summary>
public sealed class DockSideViewModel : ViewModelBase
{
    private readonly MonitorCardViewModel _card;
    private readonly bool _isLeft;

    public DockSideViewModel(MonitorCardViewModel card, bool isLeft, string title)
    {
        _card = card;
        _isLeft = isLeft;
        Title = title;
        ApplyWidthCommand = new RelayCommand(ApplyWidth);
        ApplyHoverWidthCommand = new RelayCommand(ApplyHoverWidth);
    }

    /// <summary>子块标题（左侧栏 / 右侧栏）</summary>
    public string Title { get; }

    private string _widthText = "";
    /// <summary>侧栏宽度文本（失焦或回车提交）</summary>
    public string WidthText
    {
        get => _widthText;
        set => SetProperty(ref _widthText, value);
    }

    private bool _hoverOn;
    /// <summary>浮动展开开关（切换即写入设置并联动浮动宽度行显隐）</summary>
    public bool HoverOn
    {
        get => _hoverOn;
        set
        {
            if (!SetProperty(ref _hoverOn, value)) return;
            OnPropertyChanged(nameof(HoverWidthVisible));
            _card.Owner.OnHoverEnabled(_card, _isLeft, value);
        }
    }

    private string _hoverWidthText = "";
    /// <summary>浮动展开宽度文本（失焦或回车提交）</summary>
    public string HoverWidthText
    {
        get => _hoverWidthText;
        set => SetProperty(ref _hoverWidthText, value);
    }

    /// <summary>浮动宽度行可见（跟随开关）</summary>
    public bool HoverWidthVisible => HoverOn;

    public RelayCommand ApplyWidthCommand { get; }

    public RelayCommand ApplyHoverWidthCommand { get; }

    /// <summary>按状态填充（直接写字段加通知，避免加载期触发写入回调）</summary>
    public void Apply(Services.MonitorDockState state)
    {
        _widthText = (_isLeft ? state.LeftWidth : state.RightWidth).ToString();
        _hoverOn = _isLeft ? state.LeftHoverEnabled : state.RightHoverEnabled;
        _hoverWidthText = (_isLeft ? state.LeftHoverWidth : state.RightHoverWidth).ToString();
        OnPropertyChanged(nameof(WidthText));
        OnPropertyChanged(nameof(HoverOn));
        OnPropertyChanged(nameof(HoverWidthText));
        OnPropertyChanged(nameof(HoverWidthVisible));
    }

    /// <summary>提交宽度</summary>
    public void ApplyWidth() => _card.Owner.OnPanelWidth(_card, _isLeft, WidthText);

    /// <summary>提交浮动展开宽度</summary>
    public void ApplyHoverWidth() => _card.Owner.OnHoverWidth(_card, _isLeft, HoverWidthText);
}
