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
/// 「创建变量集」窗口（[UI-2] #72 Stage 4d 第十六批）：变量集名 + 归属范围 + 聚合逻辑 +
/// 来源（通配符输入或勾选候选变量），带实时预览（匹配数与计算结果）。
/// <para>
/// 整改前是 <c>SettingsWindow.MyData.cs</c> 的 <c>ShowCreateVariableSetDialog</c>（约 250 行命令式窗口）
/// 加上与其配套的 <c>ShowPickVariablesDialog</c>（约 100 行多选弹窗）。
/// 现在窗口壳在 <c>Views/VariableSetEditWindow.xaml</c>，逻辑在本 VM；
/// <b>有意差异</b>：原「选取变量」按钮要再弹一个多选窗口，现改为窗口内直接勾选候选列表
/// （勾选结果与手工输入的通配符双向同步，最终写入设置的结果与整改前一致）。
/// </para>
/// </summary>
public sealed class VariableSetEditViewModel : ViewModelBase
{
    private readonly IMyDataSeam _seam;
    private bool _suppress;

    /// <summary>聚合逻辑下拉的取值与取值键（与整改前一致）</summary>
    private static readonly (string Tag, string NameKey)[] OpTags =
    {
        ("SUM", "common.sum"), ("AVG", "common.average"), ("MAX", "common.max"),
        ("MIN", "common.min"), ("COUNT", "common.count"),
    };

    public VariableSetEditViewModel(IMyDataSeam? seam = null)
    {
        _seam = seam ?? new MyDataSeam();

        TeamOptions.Add(new OptionItem(Lang.T("common.personal"), ""));
        foreach (var (tag, nameKey) in OpTags)
            OpOptions.Add(new OptionItem(_seam.VariableSetOpName(tag), tag));

        SelectAllCommand = new RelayCommand(() => { foreach (var c in Candidates) c.IsChecked = true; });
        ClearCommand = new RelayCommand(() => { foreach (var c in Candidates) c.IsChecked = false; });
        OkCommand = new AsyncRelayCommand(SaveAsync);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());

        _ = InitializeAsync();
    }

    /// <summary>窗口标题</summary>
    public string TitleText => Lang.T("settings.createVariableSet");

    // ==================== 注入的宿主能力（由窗口 code-behind 接线） ====================

    /// <summary>提示框（第三参为 true 时是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>创建成功（窗口据此关闭并返回 true）</summary>
    public event Action? Saved;

    /// <summary>取消（窗口据此关闭）</summary>
    public event Action? Cancelled;

    // ==================== 表单项 ====================

    private string _nameText = "";
    /// <summary>变量集名（作用域内唯一）</summary>
    public string NameText
    {
        get => _nameText;
        set => SetProperty(ref _nameText, value);
    }

    /// <summary>归属范围下拉（首项「个人」，Tag 为空串）</summary>
    public ObservableCollection<OptionItem> TeamOptions { get; } = new();

    private int _selectedTeamIndex;
    /// <summary>归属范围索引</summary>
    public int SelectedTeamIndex
    {
        get => _selectedTeamIndex;
        set => SetProperty(ref _selectedTeamIndex, value);
    }

    /// <summary>聚合逻辑下拉（求和 / 平均 / 最大 / 最小 / 计数）</summary>
    public ObservableCollection<OptionItem> OpOptions { get; } = new();

    private int _selectedOpIndex;
    /// <summary>聚合逻辑索引（切换即刷新预览）</summary>
    public int SelectedOpIndex
    {
        get => _selectedOpIndex;
        set
        {
            if (SetProperty(ref _selectedOpIndex, value)) RefreshPreview();
        }
    }

    private string _patternText = "";
    /// <summary>来源：逗号分隔的变量名与通配符（手工输入即刷新预览并同步勾选）</summary>
    public string PatternText
    {
        get => _patternText;
        set
        {
            if (!SetProperty(ref _patternText, value)) return;
            SyncChecksFromPattern();
            RefreshPreview();
        }
    }

    /// <summary>通配符说明</summary>
    public string PatternHintText => Lang.T("settings.wildcardPatternHint");

    /// <summary>候选变量（本地变量定义 + 运行中的轮询项）</summary>
    public ObservableCollection<VariableCandidateViewModel> Candidates { get; } = new();

    private bool _hasCandidates;
    /// <summary>是否有候选变量（决定列表与空态显隐）</summary>
    public bool HasCandidates
    {
        get => _hasCandidates;
        private set
        {
            if (SetProperty(ref _hasCandidates, value)) OnPropertyChanged(nameof(NoCandidatesVisible));
        }
    }

    /// <summary>无候选变量时的空态提示可见</summary>
    public bool NoCandidatesVisible => !HasCandidates;

    private string _previewText = "";
    /// <summary>实时预览：匹配数量与当前计算结果</summary>
    public string PreviewText
    {
        get => _previewText;
        private set => SetProperty(ref _previewText, value);
    }

    // ==================== 命令 ====================

    /// <summary>全选候选变量</summary>
    public RelayCommand SelectAllCommand { get; }

    /// <summary>清空候选变量勾选</summary>
    public RelayCommand ClearCommand { get; }

    /// <summary>确定（校验通过即创建并关闭）</summary>
    public AsyncRelayCommand OkCommand { get; }

    /// <summary>取消</summary>
    public RelayCommand CancelCommand { get; }

    // ==================== 加载 ====================

    /// <summary>加载团队列表与候选变量</summary>
    public async Task InitializeAsync()
    {
        try
        {
            var teams = await _seam.LoadTeamsAsync();
            if (teams != null)
                foreach (var t in teams)
                    TeamOptions.Add(new OptionItem(t.Name, t.Id));
        }
        catch
        {
            // 团队列表拉取失败不阻断创建（与整改前一致）
        }

        var candidates = _seam.VariableCandidates();
        _suppress = true;
        foreach (var key in candidates)
            Candidates.Add(new VariableCandidateViewModel(this, key));
        _suppress = false;
        HasCandidates = Candidates.Count > 0;

        SyncChecksFromPattern();
        RefreshPreview();
    }

    /// <summary>勾选变化（由候选行回调）：把勾选项与通配符一起写回来源框</summary>
    internal void OnCandidateChanged()
    {
        if (_suppress) return;
        var wild = _seam.SplitPatterns(PatternText).Where(IsWildcard).ToList();
        var picked = Candidates.Where(c => c.IsChecked).Select(c => c.Key);
        _suppress = true;
        PatternText = string.Join(", ", wild.Concat(picked));
        _suppress = false;
        RefreshPreview();
    }

    /// <summary>按来源框里的精确变量名同步勾选状态（通配符不影响勾选）</summary>
    private void SyncChecksFromPattern()
    {
        if (_suppress) return;
        var exact = new HashSet<string>(
            _seam.SplitPatterns(PatternText).Where(p => !IsWildcard(p)), StringComparer.OrdinalIgnoreCase);
        _suppress = true;
        foreach (var c in Candidates) c.SetCheckedSilently(exact.Contains(c.Key));
        _suppress = false;
    }

    /// <summary>按当前表单刷新预览（匹配数量与计算结果）</summary>
    public void RefreshPreview()
    {
        var temp = BuildTempSet();
        if (string.IsNullOrWhiteSpace(temp.Pattern))
        {
            PreviewText = Lang.T("settings.noVariablesMatchedYet");
            return;
        }
        var matched = _seam.ResolveSourceKeys(temp, Candidates.Select(c => c.Key).ToList());
        if (matched.Count == 0)
        {
            PreviewText = Lang.T("settings.noVariablesMatchedYet");
            return;
        }
        var running = _seam.RunningVariableValues();
        // 变量名允许重复：同名变量在多 Profile/账号下的值全部参与聚合
        int valueCount = matched.Sum(k => running.TryGetValue(k, out var vs) ? vs.Count : 0);
        PreviewText = Lang.TF("settings.variableMatchSummary",
            valueCount > 0 ? valueCount : matched.Count, _seam.ComputeValue(temp, running));
    }

    private VariableSet BuildTempSet() => new()
    {
        VarKey = (NameText ?? "").Trim(),
        Op = OpOptions.Count > 0 && SelectedOpIndex >= 0 && SelectedOpIndex < OpOptions.Count
            ? OpOptions[SelectedOpIndex].Tag : "SUM",
        SourceKeys = new List<string>(),   // 来源统一走通配符框（勾选后逗号分隔写回）
        Pattern = (PatternText ?? "").Trim(),
    };

    private static bool IsWildcard(string p) => p.Contains('*') || p.Contains('?');

    // ==================== 保存 ====================

    /// <summary>校验并创建变量集（名称必填、来源必填、作用域内唯一、后端权威校验）</summary>
    public async Task SaveAsync()
    {
        var temp = BuildTempSet();
        if (string.IsNullOrEmpty(temp.VarKey))
        {
            Alert(Lang.T("settings.pleaseEnterAVariable"), Lang.T("common.notice"), true);
            return;
        }
        if (temp.SourceKeys.Count == 0 && string.IsNullOrWhiteSpace(temp.Pattern))
        {
            Alert(Lang.T("settings.pleaseEnterAWildcard"), Lang.T("common.notice"), true);
            return;
        }

        string? teamId = SelectedTeamIndex > 0 && SelectedTeamIndex < TeamOptions.Count
            ? NonEmpty(TeamOptions[SelectedTeamIndex].Tag) : null;
        string? teamName = SelectedTeamIndex > 0 && SelectedTeamIndex < TeamOptions.Count
            ? TeamOptions[SelectedTeamIndex].Label : null;

        // 唯一性校验：本地变量 + 已有变量集 + 云端已登记变量集
        bool SameScope(string? setTeamId)
        {
            bool setPersonal = string.IsNullOrEmpty(setTeamId);
            bool targetPersonal = string.IsNullOrEmpty(teamId);
            return (setPersonal && targetPersonal) || (!setPersonal && !targetPersonal && setTeamId == teamId);
        }
        bool duplicated = _seam.IsVarKeyDuplicateLocally(temp.VarKey, teamId, null)
            || _seam.LoadVariableSets().Any(v => string.Equals(v.VarKey, temp.VarKey, StringComparison.OrdinalIgnoreCase) && SameScope(v.TeamId))
            || _seam.RemoteVariableSets().Any(r => string.Equals(r.Set.VarKey, temp.VarKey, StringComparison.OrdinalIgnoreCase) && SameScope(r.Set.TeamId));
        if (duplicated)
        {
            Alert(Lang.TF("settings.variableNameAlreadyExists", temp.VarKey), Lang.T("common.notice"), true);
            return;
        }

        if (!await _seam.CheckVarKeyAsync(temp.VarKey, teamId))
        {
            Alert(Lang.TF("settings.variableNameAlreadyExists", temp.VarKey), Lang.T("common.notice"), true);
            return;
        }

        temp.TeamId = teamId;
        temp.TeamName = teamName;
        _seam.AddLocalVariableSet(temp);
        Saved?.Invoke();
    }

    private static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}

/// <summary>候选变量的一行（勾选即写回来源框）</summary>
public sealed class VariableCandidateViewModel : ViewModelBase
{
    private readonly VariableSetEditViewModel _owner;

    public VariableCandidateViewModel(VariableSetEditViewModel owner, string key)
    {
        _owner = owner;
        Key = key;
    }

    /// <summary>变量名</summary>
    public string Key { get; }

    private bool _isChecked;
    /// <summary>是否勾选（变化即写回来源框）</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (!SetProperty(ref _isChecked, value)) return;
            _owner.OnCandidateChanged();
        }
    }

    /// <summary>静默设置勾选（按来源框同步时用，不触发写回）</summary>
    internal void SetCheckedSilently(bool value)
    {
        if (_isChecked == value) return;
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }
}
