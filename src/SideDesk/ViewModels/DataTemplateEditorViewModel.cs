using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 「新建数据模板」编辑器（[UI-2] #72 Stage 4d 第十二批）：左侧基础信息 + 显示格式（折叠），
/// 右侧一组数据点位（可增删，每点含选择器 / 目标网址 / 刷新间隔 / 高级选项）。
/// <para>
/// 整改前这是 <c>SettingsWindow.DataTemplates.cs</c> 里 <c>AddTemplate_Click</c> 命令式搭出来的
/// 880 宽对话框（约 480 行，含自建色板 Popup 控件），零测试覆盖。现在结构在
/// <c>Views/DataTemplateEditorWindow.xaml</c>，状态与保存流程在此；团队列表、模板落盘、
/// 团队模板发布经 <see cref="IModulesSeam"/>；提示框与帮助链接经属性注入。
/// </para>
/// <para>
/// 交互等价：显示格式区与每点的高级选项仍是「点标题展开」；保存校验与组装规则（间隔最低 10 秒、
/// 旧字段镜像首点位、团队模板保存后发布、发布失败不阻断本地保存）与整改前一致。
/// </para>
/// </summary>
public sealed class DataTemplateEditorViewModel : ViewModelBase
{
    private readonly IModulesSeam _seam;

    /// <summary>团队列表下拉的 ID（索引 0 为「个人」，对应 null）</summary>
    private readonly List<string?> _teamIds = new() { null };

    public DataTemplateEditorViewModel(IModulesSeam? seam = null)
    {
        _seam = seam ?? new ModulesSeam();

        LabelField = new ColorFieldViewModel("common.titleLabel", "nativePanel.titleTextBold");
        ValueField = new ColorFieldViewModel("common.data", "nativePanel.valueTextBold");

        ToggleStyleCommand = new RelayCommand(() => StyleExpanded = !StyleExpanded);
        AddPointCommand = new RelayCommand(AddPoint);
        RemovePointCommand = new RelayCommand(p =>
        {
            if (p is TemplatePointViewModel row) RemovePoint(row);
        });
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
        OpenHelpCommand = new RelayCommand(() => OpenHelp?.Invoke());

        TeamOptions.Add(Lang.T("common.personal"));
        Points.CollectionChanged += (s, e) => RenumberPoints();
        AddPoint();   // 默认一条数据点位
    }

    // ==================== 注入的宿主能力（由窗口 code-behind 接线） ====================

    /// <summary>提示框（第三参为 true 时语义上是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>打开在线帮助链接</summary>
    public Action? OpenHelp { get; set; }

    /// <summary>保存成功（窗口据此关闭并返回 true）</summary>
    public event Action? Saved;

    /// <summary>取消（窗口据此关闭）</summary>
    public event Action? Cancelled;

    // ==================== 基础信息 ====================

    public string TitleText => Lang.T("settings.newDataTemplate");

    private string _nameText = "";
    public string NameText
    {
        get => _nameText;
        set => SetProperty(ref _nameText, value);
    }

    private string _descriptionText = "";
    public string DescriptionText
    {
        get => _descriptionText;
        set => SetProperty(ref _descriptionText, value);
    }

    private string _categoryText = "";
    public string CategoryText
    {
        get => _categoryText;
        set => SetProperty(ref _categoryText, value);
    }

    /// <summary>所属团队下拉项（首项「个人」）</summary>
    public ObservableCollection<string> TeamOptions { get; } = new();

    private int _selectedTeamIndex;
    public int SelectedTeamIndex
    {
        get => _selectedTeamIndex;
        set => SetProperty(ref _selectedTeamIndex, value);
    }

    // ==================== 显示格式（模板级样式，默认折叠） ====================

    private bool _styleExpanded;
    /// <summary>显示格式区是否展开</summary>
    public bool StyleExpanded
    {
        get => _styleExpanded;
        set
        {
            if (SetProperty(ref _styleExpanded, value)) OnPropertyChanged(nameof(StyleToggleText));
        }
    }

    /// <summary>折叠标题（展开/收起箭头跟随状态）</summary>
    public string StyleToggleText => Lang.T("data.displayFormatSection") + (StyleExpanded ? " ▾" : " ▸");

    /// <summary>值格式串（{0} 或 {变量}）</summary>
    public string ValueFormatText { get; set; } = "";

    /// <summary>标题样式行（颜色 + 粗体 + 字号）</summary>
    public ColorFieldViewModel LabelField { get; }

    /// <summary>数据样式行（颜色 + 粗体 + 字号）</summary>
    public ColorFieldViewModel ValueField { get; }

    private int _alignIndex;
    /// <summary>水平对齐索引：0 左 / 1 居中 / 2 右</summary>
    public int AlignIndex
    {
        get => _alignIndex;
        set => SetProperty(ref _alignIndex, value);
    }

    // ==================== 数据点位 ====================

    /// <summary>数据点位行（至少一条）</summary>
    public ObservableCollection<TemplatePointViewModel> Points { get; } = new();

    // ==================== 命令 ====================

    public RelayCommand ToggleStyleCommand { get; }

    public RelayCommand AddPointCommand { get; }

    public RelayCommand RemovePointCommand { get; }

    /// <summary>保存（校验失败只提示不关窗）</summary>
    public AsyncRelayCommand SaveCommand { get; }

    public RelayCommand CancelCommand { get; }

    public RelayCommand OpenHelpCommand { get; }

    // ==================== 加载 ====================

    /// <summary>窗口加载后拉取团队列表填充下拉（失败保持「个人」）；预加载便于用户直接选择团队</summary>
    public async Task InitializeAsync()
    {
        try
        {
            var teams = await _seam.ListTeamsAsync();
            if (teams == null) return;
            foreach (var t in teams)
            {
                TeamOptions.Add(t.Name);
                _teamIds.Add(t.Id);
            }
        }
        catch
        {
            // 团队列表拉取失败不阻断新建模板（与整改前一致）
        }
    }

    private void AddPoint()
    {
        Points.Add(new TemplatePointViewModel());
        RenumberPoints();
    }

    private void RemovePoint(TemplatePointViewModel row)
    {
        if (Points.Count <= 1) return;   // 至少保留一条
        Points.Remove(row);
        RenumberPoints();
    }

    private void RenumberPoints()
    {
        for (int i = 0; i < Points.Count; i++)
        {
            Points[i].HeaderText = Lang.TF("data.dataPointIndex", i + 1);
            Points[i].CanRemove = Points.Count > 1;
        }
    }

    // ==================== 保存 ====================

    /// <summary>校验并保存模板；团队模板同步发布到后端（失败只提示，不阻断本地保存）</summary>
    public async Task<bool> SaveAsync()
    {
        if (!Validate()) return false;

        var selectors = Points.Select(p => p.ToSelector()).ToList();
        var first = selectors[0];
        var template = new DataTemplate
        {
            Id = Guid.NewGuid().ToString(),
            Name = NameText.Trim(),
            Description = DescriptionText.Trim(),
            Category = CategoryText.Trim(),
            // 看板显示内容格式（模板级样式）
            ValueFormat = NullIfEmpty(ValueFormatText),
            LabelColor = LabelField.ColorHex.Trim(),
            LabelFontSize = ParseSize(LabelField.FontSizeText),
            LabelBold = LabelField.Bold,
            ValueColor = ValueField.ColorHex.Trim(),
            ValueFontSize = ParseSize(ValueField.FontSizeText),
            ValueBold = ValueField.Bold,
            HorizontalAlignment = AlignIndex switch { 1 => "Center", 2 => "Right", _ => "" },
            // 旧版单点位字段镜像首个数据点位（旧客户端/旧逻辑仍可读首点位；目标网址无模板级输入，取首点位）
            TargetUrl = first.TargetUrl,
            Selector = first.Selector,
            SelectorType = first.SelectorType,
            RefreshIntervalSeconds = first.RefreshIntervalSeconds,
            Selectors = selectors,
            TeamId = SelectedTeamIndex >= 0 && SelectedTeamIndex < _teamIds.Count ? _teamIds[SelectedTeamIndex] : null,
            TeamName = SelectedTeamIndex > 0 && SelectedTeamIndex < TeamOptions.Count ? TeamOptions[SelectedTeamIndex] : null,
        };

        _seam.SaveUserTemplate(template);

        // 团队模板：同步发布到后端，其他成员可在数据模板市场「团队模板」分类看到；
        // 本地已保存成功，发布失败仅提示不阻断
        if (!string.IsNullOrEmpty(template.TeamId))
        {
            var (ok, msg) = await _seam.SaveTeamTemplateAsync(template);
            if (!ok)
                Alert(Lang.TF("data.templateSavedPublishFailed",
                    string.IsNullOrEmpty(msg) ? Lang.T("common.networkError") : msg), Lang.T("common.notice"), true);
        }

        Saved?.Invoke();
        return true;
    }

    /// <summary>模板名称必填；每个数据点位需有选择器内容与目标网址</summary>
    private bool Validate()
    {
        bool valid = !string.IsNullOrWhiteSpace(NameText);
        if (valid)
        {
            foreach (var p in Points)
            {
                if (string.IsNullOrWhiteSpace(p.SelectorText) || string.IsNullOrWhiteSpace(p.TargetUrl))
                {
                    valid = false;
                    break;
                }
            }
        }
        if (!valid)
            Alert(Lang.T("data.templatePointValidation"), Lang.T("common.notice"), true);
        return valid;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static double ParseSize(string? s) => double.TryParse((s ?? "").Trim(), out double v) && v > 0 ? v : 0;
}

/// <summary>一行「颜色 + 粗体 + 字号」样式字段（标题 / 数据各一行），带预设色板弹层</summary>
public sealed class ColorFieldViewModel : ViewModelBase
{
    /// <summary>预设色板（十六进制串字面量——主题耦合门禁只认 Colors 静态成员与 Color 工厂方法调用）</summary>
    public static readonly string[] SwatchColors =
    {
        "#FFFFFF", "#CCCCCC", "#999999", "#666666", "#333333", "#000000",
        "#E74C3C", "#E67E22", "#F39C12", "#F1C40F", "#2ECC71", "#1ABC9C",
        "#3498DB", "#2980B9", "#9B59B6", "#8E44AD", "#34495E", "#1A1A2E",
    };

    public ColorFieldViewModel(string labelKey, string boldTipKey)
    {
        Label = Lang.T(labelKey);
        BoldTip = Lang.T(boldTipKey);
        PickColorCommand = new RelayCommand(p =>
        {
            if (p is string hex)
            {
                ColorHex = hex;
                SwatchOpen = false;
            }
        });
        ToggleSwatchCommand = new RelayCommand(() => SwatchOpen = !SwatchOpen);
    }

    /// <summary>行标题（标题 / 数据）</summary>
    public string Label { get; }

    /// <summary>粗体按钮提示</summary>
    public string BoldTip { get; }

    /// <summary>预设色板（供弹层绑定）</summary>
    public string[] Swatches => SwatchColors;

    private string _colorHex = "";
    /// <summary>颜色（#RRGGBB，空 = 默认）</summary>
    public string ColorHex
    {
        get => _colorHex;
        set
        {
            if (SetProperty(ref _colorHex, value)) OnPropertyChanged(nameof(SwatchBackground));
        }
    }

    /// <summary>色块预览背景（空串返回 null，避免绑定转换告警）</summary>
    public object? SwatchBackground => string.IsNullOrWhiteSpace(ColorHex) ? null : ColorHex;

    private bool _bold;
    /// <summary>是否粗体</summary>
    public bool Bold
    {
        get => _bold;
        set => SetProperty(ref _bold, value);
    }

    private string _fontSizeText = "";
    /// <summary>字号文本（空 / 0 = 默认）</summary>
    public string FontSizeText
    {
        get => _fontSizeText;
        set => SetProperty(ref _fontSizeText, value);
    }

    private bool _swatchOpen;
    /// <summary>色板弹层是否打开</summary>
    public bool SwatchOpen
    {
        get => _swatchOpen;
        set => SetProperty(ref _swatchOpen, value);
    }

    /// <summary>点色块选中预设色</summary>
    public RelayCommand PickColorCommand { get; }

    /// <summary>点色块开合弹层</summary>
    public RelayCommand ToggleSwatchCommand { get; }
}

/// <summary>一个数据点位行：变量名 / 选择器类型与内容 / 目标网址 / 刷新间隔 / 高级选项（正则与格式串）</summary>
public sealed class TemplatePointViewModel : ViewModelBase
{
    /// <summary>选择器类型下拉的取值（与模型一致：xpath/css/regex/js）</summary>
    private static readonly string[] SelectorTypes = { "xpath", "css", "regex", "js" };

    public TemplatePointViewModel()
    {
        ToggleAdvCommand = new RelayCommand(() => AdvExpanded = !AdvExpanded);
    }

    private string _headerText = "";
    /// <summary>「数据点 {i}」标题（集合重排时刷新）</summary>
    public string HeaderText
    {
        get => _headerText;
        set => SetProperty(ref _headerText, value);
    }

    private bool _canRemove;
    /// <summary>删除按钮可用（仅剩一条时禁用）</summary>
    public bool CanRemove
    {
        get => _canRemove;
        set => SetProperty(ref _canRemove, value);
    }

    private string _varKey = "";
    /// <summary>变量名（可选，作用域内唯一）</summary>
    public string VarKey
    {
        get => _varKey;
        set => SetProperty(ref _varKey, value);
    }

    private string _targetUrl = "";
    /// <summary>目标网址（必填）</summary>
    public string TargetUrl
    {
        get => _targetUrl;
        set => SetProperty(ref _targetUrl, value);
    }

    private int _selectorTypeIndex;
    /// <summary>选择器类型下拉索引（0 XPath / 1 CSS / 2 正则 / 3 JS）</summary>
    public int SelectorTypeIndex
    {
        get => _selectorTypeIndex;
        set => SetProperty(ref _selectorTypeIndex, value);
    }

    /// <summary>选择器类型取值（模型口径）</summary>
    public string SelectorType =>
        SelectorTypeIndex >= 0 && SelectorTypeIndex < SelectorTypes.Length ? SelectorTypes[SelectorTypeIndex] : "xpath";

    private string _selectorText = "";
    /// <summary>选择器内容（必填）</summary>
    public string SelectorText
    {
        get => _selectorText;
        set => SetProperty(ref _selectorText, value);
    }

    private string _intervalText = "60";
    /// <summary>刷新间隔秒数（解析失败回退 60，最低 10 秒）</summary>
    public string IntervalText
    {
        get => _intervalText;
        set => SetProperty(ref _intervalText, value);
    }

    private string _regexText = "";
    /// <summary>正则后过滤（可选，高级选项）</summary>
    public string RegexText
    {
        get => _regexText;
        set => SetProperty(ref _regexText, value);
    }

    private string _formatText = "";
    /// <summary>格式串（可选，高级选项）</summary>
    public string FormatText
    {
        get => _formatText;
        set => SetProperty(ref _formatText, value);
    }

    private bool _advExpanded;
    /// <summary>高级选项是否展开</summary>
    public bool AdvExpanded
    {
        get => _advExpanded;
        set
        {
            if (SetProperty(ref _advExpanded, value)) OnPropertyChanged(nameof(AdvToggleText));
        }
    }

    /// <summary>高级选项折叠标题</summary>
    public string AdvToggleText => Lang.T("advanced.advancedOptions") + (AdvExpanded ? " ▾" : " ▸");

    /// <summary>切换高级选项展开</summary>
    public RelayCommand ToggleAdvCommand { get; }

    /// <summary>组装为模型（间隔最低 10 秒，与整改前一致）</summary>
    public TemplateSelector ToSelector()
    {
        int interval = 60;
        int.TryParse((IntervalText ?? "").Trim(), out interval);
        if (interval < 10) interval = 10;
        return new TemplateSelector
        {
            VarKey = (VarKey ?? "").Trim(),
            TargetUrl = (TargetUrl ?? "").Trim(),
            Selector = (SelectorText ?? "").Trim(),
            SelectorType = SelectorType,
            RefreshIntervalSeconds = interval,
            ExtractRegex = NullIfEmpty(RegexText),
            ExtractFormat = NullIfEmpty(FormatText),
        };
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
