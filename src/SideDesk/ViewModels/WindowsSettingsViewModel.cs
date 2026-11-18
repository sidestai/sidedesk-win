using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-微屏窗口页（[UI-2] #72 Stage 4d 第十五批）：本地窗口列表（序号 / 名称 / 类型 / 卡片数 /
/// 显示开关 / ⋯ 操作）、导入微屏、我的分享入口。
/// <para>
/// 整改前这些控件由 <c>SettingsWindow.xaml.cs</c> 的 <c>#region 微屏窗口管理</c> 维护：
/// 列表靠 <c>BuildWindowRow</c> 命令式建行 UI，「显示」复选框与 ⋯ 菜单各自订阅事件，
/// 导入与我的分享各是一次命令式搭窗，零测试覆盖。
/// 现在：窗口读写与 HTTP 流程经 <see cref="IWindowsSeam"/> 注入替身；
/// 输入框（导入短码）、行操作菜单、结构编辑器、我的分享窗口、分享对话框经属性注入，VM 不碰 WPF 与磁盘。
/// </para>
/// <para>
/// 有意差异：窗口行由 ItemsControl + DataTemplate 呈现（原为代码逐个 new Border/Grid）；
/// ⋯ 按钮的菜单仍是页面弹（纯视图动作），但菜单里的三项动作都在本 VM。
/// </para>
/// </summary>
public sealed class WindowsSettingsViewModel : ViewModelBase
{
    private readonly IWindowsSeam _seam;

    public WindowsSettingsViewModel(IWindowsSeam? seam = null)
    {
        _seam = seam ?? new WindowsSeam();

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        ImportCommand = new AsyncRelayCommand(ImportAsync);
        MySharesCommand = new RelayCommand(() => OpenMyShares());

        _ = RefreshAsync();
    }

    // ==================== 注入的宿主能力（由页面 code-behind 接线） ====================

    /// <summary>提示框（第三参为 true 时语义上是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>确认框：返回 true 表示用户确认</summary>
    public Func<string, string, bool> Confirm { get; set; } = (msg, title) => true;

    /// <summary>请求导入用的分享短码 / 链接（用户取消返回 null）</summary>
    public Func<string?> RequestShareCode { get; set; } = () => null;

    /// <summary>弹出某行的操作菜单（编辑 / 分享 / 删除）</summary>
    public Action<WindowRowViewModel, object?> OpenRowMenu { get; set; } = (row, target) => { };

    /// <summary>打开窗口结构编辑器（参数为本地窗口 Id）</summary>
    public Action<string> OpenStructureEditor { get; set; } = _ => { };

    /// <summary>打开「我的分享」窗口</summary>
    public Action OpenMyShares { get; set; } = () => { };

    /// <summary>弹出分享对话框（barServerId, itemServerId, 标题）</summary>
    public Action<string, string?, string> ShowCreateShare { get; set; } = (bar, item, title) => { };

    // ==================== 列表 ====================

    /// <summary>本地窗口行</summary>
    public ObservableCollection<WindowRowViewModel> LocalRows { get; } = new();

    /// <summary>团队窗口行（只读）</summary>
    public ObservableCollection<WindowRowViewModel> TeamRows { get; } = new();

    private bool _hasLocalRows;
    /// <summary>是否有本地窗口</summary>
    public bool HasLocalRows
    {
        get => _hasLocalRows;
        private set => SetProperty(ref _hasLocalRows, value);
    }

    private bool _hasTeamRows;
    /// <summary>是否有团队窗口</summary>
    public bool HasTeamRows
    {
        get => _hasTeamRows;
        private set => SetProperty(ref _hasTeamRows, value);
    }

    private bool _noRowsVisible;
    /// <summary>空态提示可见（本地与团队都没有）</summary>
    public bool NoRowsVisible
    {
        get => _noRowsVisible;
        private set => SetProperty(ref _noRowsVisible, value);
    }

    // ==================== 命令 ====================

    /// <summary>刷新窗口列表</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>导入微屏（输入分享短码 / 链接）</summary>
    public AsyncRelayCommand ImportCommand { get; }

    /// <summary>打开「我的分享」窗口</summary>
    public RelayCommand MySharesCommand { get; }

    // ==================== 加载 ====================

    /// <summary>切换到本页时调用：重读窗口列表</summary>
    public void OnPageShown() => _ = RefreshAsync();

    // 刷新世代：构造与 OnPageShown 都会 fire-and-forget 触发 RefreshAsync，两次重叠时
    // 旧实现的 Clear 在 await 之前、Add 在 await 之后，交错执行会把同一条团队 bar 叠加成两行
    // （序号都为 1，显示状态一新一旧）。只认最新世代：先取数，落后即丢弃，再原子 Clear+Add。
    private int _refreshGen;

    /// <summary>加载并显示所有窗口（本地 + 服务器团队窗口）</summary>
    public async Task RefreshAsync()
    {
        int gen = ++_refreshGen;
        var team = await _seam.LoadTeamRowsAsync();
        if (gen != _refreshGen) return;   // 已被更新的刷新取代：丢弃本次结果，不触碰集合

        // 取数完成后无 await，Clear+Add 在 UI 线程上原子执行，不会被另一次刷新交错
        var local = _seam.LoadLocalRows();
        LocalRows.Clear();
        foreach (var row in local)
            LocalRows.Add(new WindowRowViewModel(row, _seam));

        TeamRows.Clear();
        foreach (var row in team)
            TeamRows.Add(new WindowRowViewModel(row, _seam));

        HasLocalRows = LocalRows.Count > 0;
        HasTeamRows = TeamRows.Count > 0;
        NoRowsVisible = !HasLocalRows && !HasTeamRows;
    }

    /// <summary>导入微屏：请求短码 → 服务端导入 → 提示结果并刷新列表</summary>
    public async Task ImportAsync()
    {
        string? input = RequestShareCode();
        if (string.IsNullOrWhiteSpace(input)) return;

        var result = await _seam.ImportShareAsync(input.Trim());
        Alert(result.Message, result.Ok ? Lang.T("common.importSucceeded") : Lang.T("common.error"), !result.Ok);
        if (result.Added) await RefreshAsync();
    }

    // ==================== 行操作（由页面菜单调用） ====================

    /// <summary>打开某行的操作菜单</summary>
    public void OpenMenu(WindowRowViewModel row, object? menuTarget) => OpenRowMenu(row, menuTarget);

    /// <summary>编辑窗口结构（仅本地窗口；只读团队窗口不可编辑）</summary>
    public void EditWindow(WindowRowViewModel row)
    {
        if (string.IsNullOrEmpty(row.LocalId)) return;
        if (!row.CanEdit) return;
        if (_seam.GetWindowName(row.LocalId) == null)
        {
            Alert(Lang.T("settings.noLocalConfigurationFound"), Lang.T("common.notice"), true);
            return;
        }
        OpenStructureEditor(row.LocalId);
    }

    /// <summary>分享整个微屏（需已同步到服务端）</summary>
    public void ShareWindow(WindowRowViewModel row)
    {
        if (string.IsNullOrEmpty(row.ServerId)) return;
        ShowCreateShare(row.ServerId, null, Lang.T("settings.createShare"));
    }

    /// <summary>删除窗口（确认后执行并刷新）</summary>
    public async Task DeleteWindowAsync(WindowRowViewModel row)
    {
        if (string.IsNullOrEmpty(row.LocalId)) return;
        if (!Confirm(Lang.T("settings.deleteThisWindow"), Lang.T("cloudDrive.confirmDeletion"))) return;

        _seam.DeleteWindow(row.LocalId, row.ServerId);
        await RefreshAsync();
    }

    // ==================== 子窗口 VM 工厂（页面复用同一 seam） ====================

    /// <summary>创建窗口结构编辑器 VM</summary>
    public WindowStructureEditorViewModel CreateStructureEditor(string localId)
        => new(_seam, localId, _seam.GetWindowName(localId) ?? "");

    /// <summary>创建「我的分享」窗口 VM</summary>
    public MySharesViewModel CreateMyShares() => new(_seam);
}

/// <summary>窗口列表的一行：「显示」开关直接写回宿主（同步两侧 dock 并刷新主窗口）；
/// 未 dock 的团队 bar 勾「显示」即显式 dock 成本地团队窗口（只读只门控编辑，不门控显示）</summary>
public sealed class WindowRowViewModel : ViewModelBase
{
    private readonly IWindowsSeam _seam;

    public WindowRowViewModel(WindowRowData data, IWindowsSeam seam)
    {
        _seam = seam;
        Index = data.Index;
        Name = data.Name;
        TypeText = data.TypeText;
        ModuleText = data.ModuleText;
        _localId = data.LocalId;
        ServerId = data.ServerId;
        IsTeam = data.OwnerType == "team";
        CorpId = data.CorpId;
        CanEdit = data.CanEdit;
        CanDelete = data.CanDelete;
        ToggleEnabled = data.ToggleEnabled;
        _showInTabs = data.ShowInTabs;
    }

    /// <summary>序号</summary>
    public string Index { get; }

    /// <summary>窗口名（可含 emoji）</summary>
    public string Name { get; }

    /// <summary>类型列（本地：原生 / 网页；团队：可编辑 / 只读）</summary>
    public string TypeText { get; }

    /// <summary>卡片数列</summary>
    public string ModuleText { get; }

    private string? _localId;
    /// <summary>本地窗口 Id（未 dock 的团队 bar 为 null；dock 成功后就地回写）</summary>
    public string? LocalId
    {
        get => _localId;
        private set
        {
            if (SetProperty(ref _localId, value))
            {
                OnPropertyChanged(nameof(IsLocal));
                OnPropertyChanged(nameof(CanShare));
            }
        }
    }

    /// <summary>服务端 bar Id（未同步为 null）</summary>
    public string? ServerId { get; }

    /// <summary>是否本地窗口（已 dock）</summary>
    public bool IsLocal => !string.IsNullOrEmpty(LocalId);

    /// <summary>是否团队窗口（团队 bar 的删除按服务端权限门控，不走本地个人窗删除路径）</summary>
    public bool IsTeam { get; }

    /// <summary>团队加密串（显式 dock 时写入本地窗口 CorpId）</summary>
    public string? CorpId { get; }

    /// <summary>能否编辑窗口内元素/卡片（只读团队 bar 为 false）；菜单「编辑」按此门控</summary>
    public bool CanEdit { get; }

    /// <summary>能否删除（服务端按归属/团队权限判定）；菜单「删除」按此门控</summary>
    public bool CanDelete { get; }

    /// <summary>「显示」复选框可用（团队窗口也可切换显示——只读只门控内容编辑，不门控显示）</summary>
    public bool ToggleEnabled { get; }

    /// <summary>菜单里是否提供「分享」（需已同步到服务端）</summary>
    public bool CanShare => IsLocal && !string.IsNullOrEmpty(ServerId);

    private bool _showInTabs;
    /// <summary>是否显示在顶部标签栏（切换即同步两侧 dock 并刷新主窗口）</summary>
    public bool ShowInTabs
    {
        get => _showInTabs;
        set
        {
            if (!SetProperty(ref _showInTabs, value)) return;
            if (!string.IsNullOrEmpty(LocalId))
            {
                _seam.SetShowInTabs(LocalId, value);
            }
            else if (IsTeam && !string.IsNullOrEmpty(ServerId) && value)
            {
                // 未 dock 的团队 bar：显式 dock（建本地团队窗口 + 进两侧 dock + 后台对账补齐模块），就地回写 LocalId
                string? id = _seam.DockTeamBar(ServerId, Name, CorpId);
                if (!string.IsNullOrEmpty(id))
                {
                    LocalId = id;
                }
                else
                {
                    // dock 失败：回退开关，避免「已勾选但实际未显示」的假状态
                    _showInTabs = false;
                    OnPropertyChanged(nameof(ShowInTabs));
                }
            }
        }
    }
}
