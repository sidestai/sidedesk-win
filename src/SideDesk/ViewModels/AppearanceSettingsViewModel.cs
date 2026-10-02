using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>
/// 外观页的宿主能力（默认实现读写 AppSettings 并联动主题管理器；单测注入替身）。
/// </summary>
public interface IAppearanceSeam
{
    /// <summary>主题模式：Dark / Light / System（赋值即落盘并立即应用）</summary>
    string ThemeMode { get; set; }

    /// <summary>自定义配色主题名（空 = 使用纯 XAML 深浅主题）</summary>
    string CurrentTheme { get; set; }

    /// <summary>读取全部自定义主题：显示名用系统名，文件名用于中文译名匹配</summary>
    IReadOnlyList<(string Name, string FileName)> LoadThemes();

    /// <summary>应用自定义主题；name 为空表示清除 JSON 覆盖还原 XAML 主题。主题不存在返回 false</summary>
    bool ApplyCustomTheme(string? name);

    /// <summary>背景透明度（0-100）</summary>
    double BackgroundOpacity { get; set; }

    /// <summary>卡片内字体大小（9-24）</summary>
    double CardFontSize { get; set; }

    /// <summary>隐藏卡片外框时同时隐藏标题</summary>
    bool HideModuleTitle { get; set; }

    /// <summary>显示通知条</summary>
    bool ShowNotificationStrip { get; set; }

    /// <summary>分享卡片边框颜色</summary>
    string ShareBorderColor { get; set; }

    /// <summary>团队卡片边框颜色</summary>
    string TeamBorderColor { get; set; }
}

/// <summary>seam 的真实实现：读写 AppSettings，主题经 <c>App.ApplyTheme</c> 与 <c>ThemeManager</c>。</summary>
internal sealed class AppearanceSeam : IAppearanceSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static AppSettings Instance => Framework.AppSettings.Instance;

    public string ThemeMode
    {
        get => Host?.AppSettings.ThemeMode ?? "Dark";
        set
        {
            if (Host is not { } app) return;
            app.AppSettings.ThemeMode = value;
            app.AppSettings.Save();
            App.ApplyTheme(value);
        }
    }

    public string CurrentTheme
    {
        get => Instance.CurrentTheme;
        set => Instance.CurrentTheme = value;
    }

    public IReadOnlyList<(string Name, string FileName)> LoadThemes()
    {
        var list = new List<(string Name, string FileName)>();
        foreach (var theme in Services.ThemeManager.LoadThemes())
            list.Add((theme.Name, theme.FileName));
        return list;
    }

    public bool ApplyCustomTheme(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            // 默认：清除 JSON 覆盖，还原 XAML 主题
            Services.ThemeManager.ClearTheme();
            Instance.CurrentTheme = "";
            Instance.Save();
            return true;
        }

        var theme = Services.ThemeManager.GetThemeByName(name);
        if (theme == null) return false;
        Services.ThemeManager.ApplyTheme(theme);
        Instance.CurrentTheme = theme.Name;
        Instance.Save();
        return true;
    }

    public double BackgroundOpacity
    {
        get => Host?.AppSettings.BackgroundOpacity ?? 100;
        set
        {
            if (Host is not { } app) return;
            app.AppSettings.BackgroundOpacity = value;
            app.AppSettings.Save();
        }
    }

    public double CardFontSize
    {
        get => Instance.CardFontSize;
        set
        {
            Instance.CardFontSize = value;
            Instance.Save();
        }
    }

    public bool HideModuleTitle
    {
        get => Instance.HideModuleTitle;
        set
        {
            Instance.HideModuleTitle = value;
            Instance.Save();
        }
    }

    public bool ShowNotificationStrip
    {
        get => Host?.AppSettings.ShowNotificationStrip ?? true;
        set
        {
            if (Host is not { } app) return;
            app.AppSettings.ShowNotificationStrip = value;
            app.AppSettings.Save();
        }
    }

    public string ShareBorderColor
    {
        get => Instance.ShareBorderColor;
        set
        {
            Instance.ShareBorderColor = value;
            Instance.Save();
        }
    }

    public string TeamBorderColor
    {
        get => Instance.TeamBorderColor;
        set
        {
            Instance.TeamBorderColor = value;
            Instance.Save();
        }
    }
}

/// <summary>
/// 设置-外观页（[UI-2] #72 Stage 4d 第十批）：主题模式 / 配色主题 / 背景透明度 /
/// 隐藏标题 / 通知条 / 分享与团队卡片边框色 / 卡片内字体大小。
/// <para>
/// 整改前这些控件的处理器散在 <c>SettingsWindow.xaml.cs</c> 的主题区，初值写在跨全页的
/// <c>LoadCurrentSettings()</c> 里，色板靠命令式建 Border、边框色靠 <c>BrushConverter</c> 校验，零测试覆盖。
/// 现在：设置与主题管理器经 <see cref="IAppearanceSeam"/> 注入替身；「刷新宿主面板 / 应用通知条 /
/// 应用面板透明度」三个动作经钩子注入；颜色校验经 <see cref="IsValidColor"/> 注入（默认十六进制正则，
/// 真实实现用 WPF 的 BrushConverter 以保持与整改前一致的宽口径）。
/// </para>
/// </summary>
public sealed class AppearanceSettingsViewModel : ViewModelBase
{
    /// <summary>背景透明度范围</summary>
    private const double MinOpacity = 0;
    private const double MaxOpacity = 100;

    /// <summary>卡片内字体大小范围（与 AppSettings.CardFontSize 一致）</summary>
    private const double MinCardFont = 9;
    private const double MaxCardFont = 24;

    /// <summary>预设色板（点击即应用；十六进制串字面量——主题耦合门禁只认 Colors 静态成员与 Color 工厂方法调用，故这里安全）</summary>
    private static readonly string[] BorderColorPresets =
        { "#A855F7", "#3B82F6", "#10B981", "#F59E0B", "#EF4444", "#EC4899", "#06B6D4", "#8E8E8E" };

    /// <summary>配色主题中文显示名（仅中文语言时生效；键为主题文件名无扩展名，比 JSON 内 name 更稳定）</summary>
    private static readonly Dictionary<string, string> ThemeZhNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AuroraDream_Purple"] = "极光之梦·紫",
        ["CyberBlue_Neon"] = "赛博蓝·霓虹",
        ["DarkFlat_Classic"] = "扁平暗色·经典",
        ["DarkNeo_Modern"] = "新式暗色·现代",
        ["DeepOcean_Blue"] = "深海·蓝",
        ["Dracula_Vampire"] = "德古拉·吸血鬼",
        ["LightPure_Elegant"] = "纯净亮色·优雅",
        ["MatrixGreen_Terminal"] = "矩阵绿·终端",
        ["Monokai_Pro"] = "Monokai 专业版",
        ["SolarAmber_Warm"] = "日光琥珀·暖",
    };

    /// <summary>十六进制颜色（#RGB / #RRGGBB / #AARRGGBB）——默认可注入校验器，不依赖 WPF</summary>
    private static readonly Regex HexColor = new(@"^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);

    private readonly IAppearanceSeam _seam;
    private readonly Func<bool> _isChinese;

    public AppearanceSettingsViewModel(IAppearanceSeam? seam = null, Func<bool>? isChinese = null)
    {
        _seam = seam ?? new AppearanceSeam();
        _isChinese = isChinese ?? (() => Lang.Current.StartsWith("zh", StringComparison.OrdinalIgnoreCase));

        PickSwatchCommand = new RelayCommand(p =>
        {
            if (p is BorderSwatchViewModel swatch) ApplyBorderColor(swatch.IsShare, swatch.ColorHex);
        });
        ApplyBgOpacityCommand = new RelayCommand(ApplyBgOpacity);
        ApplyCardFontSizeCommand = new RelayCommand(ApplyCardFontSize);
        ApplyBorderColorCommand = new RelayCommand(p =>
        {
            string side = p as string ?? "share";
            ApplyBorderColor(isShare: side != "team", side == "team" ? TeamColorText : ShareColorText);
        });

        Load();
    }

    // ==================== 注入的宿主能力（由页面 code-behind 接线） ====================

    /// <summary>校验颜色是否合法（真实实现用 BrushConverter，保持与整改前一致的宽口径）</summary>
    public Func<string, bool> IsValidColor { get; set; } = color => HexColor.IsMatch(color ?? "");

    /// <summary>重新渲染所有主窗口的原生面板（隐藏标题 / 字号 / 边框色变化后调用）</summary>
    public Action? RefreshHostPanels { get; set; }

    /// <summary>应用所有主窗口的通知条显隐</summary>
    public Action? ApplyNotificationStrip { get; set; }

    /// <summary>应用面板背景透明度到所有主窗口</summary>
    public Action? ApplyPanelBackgroundOpacity { get; set; }

    // ==================== 主题模式 / 配色主题 ====================

    private int _themeModeIndex;
    /// <summary>主题模式下拉索引：0 深色 / 1 浅色 / 2 跟随系统（与整改前的映射一致）</summary>
    public int ThemeModeIndex
    {
        get => _themeModeIndex;
        set
        {
            if (!SetProperty(ref _themeModeIndex, value) || _suppress) return;
            _seam.ThemeMode = value switch { 1 => "Light", 2 => "System", _ => "Dark" };
        }
    }

    /// <summary>配色主题下拉项（首项为「默认」）</summary>
    public ObservableCollection<string> ThemeOptions { get; } = new();

    private int _selectedThemeIndex;
    /// <summary>配色主题下拉索引：0 = 默认（纯 XAML 深浅主题）</summary>
    public int SelectedThemeIndex
    {
        get => _selectedThemeIndex;
        set
        {
            if (!SetProperty(ref _selectedThemeIndex, value) || _suppressTheme || _suppress) return;
            string? name = value <= 0 ? null : _themeNames.Count > value - 1 ? _themeNames[value - 1] : null;
            _seam.ApplyCustomTheme(name);
        }
    }

    /// <summary>当前下拉里自定义主题的文件名（索引 1 起）</summary>
    private readonly List<string> _themeNames = new();

    /// <summary>与 _themeNames 平行的主题文件名（还原选中时两者都容忍，与整改前一致）</summary>
    private readonly List<string> _themeFileNames = new();

    /// <summary>语言切换后重建配色主题下拉（中文时显示中文译名），保持当前选中项</summary>
    public void ReloadCustomThemes()
    {
        _suppressTheme = true;
        try
        {
            int keep = SelectedThemeIndex;
            var themes = _seam.LoadThemes();
            _themeNames.Clear();
            _themeFileNames.Clear();
            ThemeOptions.Clear();
            ThemeOptions.Add(Lang.T("common.default"));
            foreach (var (name, fileName) in themes)
            {
                _themeNames.Add(name);
                _themeFileNames.Add(fileName);
                ThemeOptions.Add(DisplayName(name, fileName));
            }
            SelectedThemeIndex = keep >= 0 && keep < ThemeOptions.Count ? keep : 0;
        }
        finally
        {
            _suppressTheme = false;
        }
    }

    /// <summary>配色主题显示名：当前语言为中文时给中文译名，其余语言（或无译文的新主题）显示主题原名</summary>
    private string DisplayName(string name, string fileName)
        => _isChinese() && ThemeZhNames.TryGetValue(fileName, out var zh) ? zh : name;

    // ==================== 背景透明度 / 卡片字号 ====================

    private string _bgOpacityText = "";
    /// <summary>背景透明度输入文本（失焦或回车提交）</summary>
    public string BgOpacityText
    {
        get => _bgOpacityText;
        set => SetProperty(ref _bgOpacityText, value);
    }

    /// <summary>提交透明度：合法且变化则落盘并应用，非法回退当前值</summary>
    public void ApplyBgOpacity()
    {
        if (_suppress) return;
        if (!double.TryParse(BgOpacityText, out double opacity) || opacity < MinOpacity || opacity > MaxOpacity)
        {
            BgOpacityText = _seam.BackgroundOpacity.ToString("F0");
            return;
        }
        if (opacity != _seam.BackgroundOpacity)
        {
            _seam.BackgroundOpacity = opacity;
            ApplyPanelBackgroundOpacity?.Invoke();
        }
    }

    private string _cardFontSizeText = "";
    /// <summary>卡片内字体大小输入文本（失焦或回车提交）</summary>
    public string CardFontSizeText
    {
        get => _cardFontSizeText;
        set => SetProperty(ref _cardFontSizeText, value);
    }

    /// <summary>提交卡片字号：限定 9-24，非法回退当前值；变化时刷新宿主面板</summary>
    public void ApplyCardFontSize()
    {
        if (_suppress) return;
        if (!double.TryParse(CardFontSizeText, out double size) || size < MinCardFont || size > MaxCardFont)
        {
            CardFontSizeText = _seam.CardFontSize.ToString("F0");
            return;
        }
        if (size != _seam.CardFontSize)
        {
            _seam.CardFontSize = size;
            CardFontSizeText = _seam.CardFontSize.ToString("F0");
            RefreshHostPanels?.Invoke();
        }
    }

    // ==================== 两个开关 ====================

    private bool _hideModuleTitle;
    /// <summary>隐藏卡片外框时同时隐藏标题</summary>
    public bool HideModuleTitle
    {
        get => _hideModuleTitle;
        set
        {
            if (!SetProperty(ref _hideModuleTitle, value) || _suppress) return;
            _seam.HideModuleTitle = value;
            RefreshHostPanels?.Invoke();
        }
    }

    private bool _showNotificationStrip;
    /// <summary>显示通知条</summary>
    public bool ShowNotificationStrip
    {
        get => _showNotificationStrip;
        set
        {
            if (!SetProperty(ref _showNotificationStrip, value) || _suppress) return;
            _seam.ShowNotificationStrip = value;
            ApplyNotificationStrip?.Invoke();
        }
    }

    // ==================== 边框颜色与色板 ====================

    private string _shareColorText = "";
    /// <summary>分享卡片边框色输入文本</summary>
    public string ShareColorText
    {
        get => _shareColorText;
        set => SetProperty(ref _shareColorText, value);
    }

    private string _teamColorText = "";
    /// <summary>团队卡片边框色输入文本</summary>
    public string TeamColorText
    {
        get => _teamColorText;
        set => SetProperty(ref _teamColorText, value);
    }

    /// <summary>分享卡片预设色板</summary>
    public ObservableCollection<BorderSwatchViewModel> ShareSwatches { get; } = new();

    /// <summary>团队卡片预设色板</summary>
    public ObservableCollection<BorderSwatchViewModel> TeamSwatches { get; } = new();

    /// <summary>点击色块即应用</summary>
    public RelayCommand PickSwatchCommand { get; }

    /// <summary>提交透明度</summary>
    public RelayCommand ApplyBgOpacityCommand { get; }

    /// <summary>提交卡片字号</summary>
    public RelayCommand ApplyCardFontSizeCommand { get; }

    /// <summary>提交边框颜色（参数为 "share" / "team"，供输入框回车使用）</summary>
    public RelayCommand ApplyBorderColorCommand { get; }

    /// <summary>提交边框颜色：非法值回退为当前设置值；变化时落盘、刷新色板高亮与宿主面板</summary>
    public void ApplyBorderColor(bool isShare, string? color)
    {
        if (_suppress) return;

        string text = (color ?? "").Trim();
        string current = isShare ? _seam.ShareBorderColor : _seam.TeamBorderColor;
        if (!IsValidColor(text))
        {
            // 非法色值回退为当前值
            if (isShare) ShareColorText = current;
            else TeamColorText = current;
            return;
        }

        if (isShare) _seam.ShareBorderColor = text;
        else _seam.TeamBorderColor = text;

        if (isShare) ShareColorText = text;
        else TeamColorText = text;

        UpdateSwatchHighlight(isShare, text);
        RefreshHostPanels?.Invoke();
    }

    private void UpdateSwatchHighlight(bool isShare, string? currentColor)
    {
        foreach (var swatch in isShare ? ShareSwatches : TeamSwatches)
            swatch.IsSelected = string.Equals(swatch.ColorHex, (currentColor ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // ==================== 加载 ====================

    private bool _suppress;
    private bool _suppressTheme;

    /// <summary>切换到本页时调用：按当前设置重读各控件</summary>
    public void OnPageShown() => Load();

    /// <summary>读取设置填充控件（等价于整改前 LoadCurrentSettings 里属于本页的 18 行）</summary>
    public void Load()
    {
        _suppress = true;
        try
        {
            ThemeModeIndex = _seam.ThemeMode?.ToLower() switch
            {
                "light" => 1,
                "system" => 2,
                _ => 0,
            };
            ReloadCustomThemes();
            // 按保存的自定义主题名还原选中项（文件名或显示名匹配，与整改前一致）
            string saved = _seam.CurrentTheme;
            int index = 0;
            if (!string.IsNullOrWhiteSpace(saved))
                for (int i = 0; i < _themeNames.Count; i++)
                {
                    bool hit = string.Equals(_themeNames[i], saved, StringComparison.OrdinalIgnoreCase)
                        || (_themeFileNames.Count > i && string.Equals(_themeFileNames[i], saved, StringComparison.OrdinalIgnoreCase));
                    if (hit)
                    {
                        index = i + 1;
                        break;
                    }
                }
            _suppressTheme = true;
            SelectedThemeIndex = index < ThemeOptions.Count ? index : 0;
            _suppressTheme = false;

            BgOpacityText = _seam.BackgroundOpacity.ToString("F0");
            CardFontSizeText = _seam.CardFontSize.ToString("F0");
            HideModuleTitle = _seam.HideModuleTitle;
            ShowNotificationStrip = _seam.ShowNotificationStrip;
            ShareColorText = _seam.ShareBorderColor;
            TeamColorText = _seam.TeamBorderColor;
            BuildSwatches(ShareSwatches, isShare: true, current: _seam.ShareBorderColor);
            BuildSwatches(TeamSwatches, isShare: false, current: _seam.TeamBorderColor);
        }
        finally
        {
            _suppress = false;
        }
    }

    private static void BuildSwatches(ObservableCollection<BorderSwatchViewModel> target, bool isShare, string? current)
    {
        target.Clear();
        foreach (var color in BorderColorPresets)
            target.Add(new BorderSwatchViewModel(color, isShare)
            {
                IsSelected = string.Equals(color, (current ?? "").Trim(), StringComparison.OrdinalIgnoreCase),
            });
    }
}

/// <summary>一个预设色块：颜色 + 属于分享还是团队 + 是否当前选中</summary>
public sealed class BorderSwatchViewModel : ViewModelBase
{
    public BorderSwatchViewModel(string colorHex, bool isShare)
    {
        ColorHex = colorHex;
        IsShare = isShare;
    }

    /// <summary>颜色（十六进制，直接给 XAML 的 Brush 转换器）</summary>
    public string ColorHex { get; }

    /// <summary>属于分享卡片（否则团队卡片）</summary>
    public bool IsShare { get; }

    private bool _isSelected;
    /// <summary>当前选中（选中时描边高亮）</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
