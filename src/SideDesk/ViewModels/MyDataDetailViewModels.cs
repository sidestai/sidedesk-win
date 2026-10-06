using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>详情行上的一个动作按钮</summary>
public sealed record MyDataRowAction(string Text, RelayCommand Command, string? Tooltip = null);

/// <summary>详情列表的一行：标题 + 次级说明 + 可选 ToolTip + 行内动作（删除 / 刷新 / 断开）</summary>
public sealed class MyDataRowViewModel : ViewModelBase
{
    public MyDataRowViewModel(string title, string? sub = null, string? tooltip = null,
        IReadOnlyList<MyDataRowAction>? actions = null, RelayCommand? activate = null,
        bool isDone = false, bool showCheckIcon = false)
    {
        Title = title;
        Sub = sub;
        Tooltip = tooltip;
        Actions = actions ?? Array.Empty<MyDataRowAction>();
        ActivateCommand = activate;
        IsDone = isDone;
        ShowCheckIcon = showCheckIcon;
    }

    /// <summary>主文本</summary>
    public string Title { get; }

    /// <summary>次级说明</summary>
    public string? Sub { get; }

    public bool HasSub => !string.IsNullOrEmpty(Sub);

    /// <summary>ToolTip 全文（可选）</summary>
    public string? Tooltip { get; }

    public bool HasTooltip => !string.IsNullOrEmpty(Tooltip);

    /// <summary>行内动作按钮（无按钮时为空表）</summary>
    public IReadOnlyList<MyDataRowAction> Actions { get; }

    public bool HasActions => Actions.Count > 0;

    /// <summary>点击整行（如便签打开编辑浮窗）</summary>
    public RelayCommand? ActivateCommand { get; }

    public bool IsActivatable => ActivateCommand != null;

    /// <summary>是否勾选态（仅待办行使用，由 XAML 画 SVG 勾选框）</summary>
    public bool IsDone { get; }

    /// <summary>是否显示勾选框图标（仅待办行）</summary>
    public bool ShowCheckIcon { get; }
}

/// <summary>详情窗口的页签（屏幕时长的时/日/月/年）</summary>
public sealed class MyDataTabViewModel : ViewModelBase
{
    private readonly MyDataDetailViewModelBase _owner;

    public MyDataTabViewModel(MyDataDetailViewModelBase owner, string text, Func<Task> load)
    {
        _owner = owner;
        Text = text;
        SelectCommand = new RelayCommand(() => _ = owner.ActivateTabAsync(this, load));
    }

    /// <summary>页签文案</summary>
    public string Text { get; }

    /// <summary>选中该页签</summary>
    public RelayCommand SelectCommand { get; }

    private bool _isActive;
    /// <summary>是否当前选中（选中的按钮用主色调）</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

/// <summary>
/// 详情窗口 VM 基类（[UI-2] #72 Stage 4d 第十六批）：详情窗口是同一个壳
/// （<c>Views/MyDataDetailWindow.xaml</c>），差别只在标题、行集合、可选顶部动作与可选页签。
/// </summary>
public abstract class MyDataDetailViewModelBase : ViewModelBase
{
    protected MyDataDetailViewModelBase(string titleText) => TitleText = titleText;

    /// <summary>窗口标题</summary>
    public string TitleText { get; }

    /// <summary>列表行</summary>
    public ObservableCollection<MyDataRowViewModel> Rows { get; } = new();

    private string _statusText = "";
    /// <summary>状态文本（空态 / 加载中 / 失败）</summary>
    public string StatusText
    {
        get => _statusText;
        protected set => SetProperty(ref _statusText, value);
    }

    private bool _statusVisible = true;
    /// <summary>状态文本可见</summary>
    public bool StatusVisible
    {
        get => _statusVisible;
        protected set => SetProperty(ref _statusVisible, value);
    }

    // ---------- 可选顶部动作（变量详情的「创建变量集」） ----------

    private string _topActionText = "";
    /// <summary>顶部按钮文案</summary>
    public string TopActionText
    {
        get => _topActionText;
        private set => SetProperty(ref _topActionText, value);
    }

    private RelayCommand? _topActionCommand;
    /// <summary>顶部按钮命令</summary>
    public RelayCommand? TopActionCommand
    {
        get => _topActionCommand;
        private set
        {
            if (SetProperty(ref _topActionCommand, value)) OnPropertyChanged(nameof(HasTopAction));
        }
    }

    /// <summary>是否有顶部动作按钮</summary>
    public bool HasTopAction => TopActionCommand != null;

    /// <summary>设置顶部动作按钮（供子类构造时调用）</summary>
    protected void SetTopAction(string text, RelayCommand command)
    {
        TopActionText = text;
        TopActionCommand = command;
    }

    // ---------- 可选页签（屏幕时长） ----------

    /// <summary>页签</summary>
    public ObservableCollection<MyDataTabViewModel> Tabs { get; } = new();

    /// <summary>是否有页签行</summary>
    public bool HasTabs => Tabs.Count > 0;

    /// <summary>切换页签（由 <see cref="MyDataTabViewModel"/> 调用）</summary>
    internal async Task ActivateTabAsync(MyDataTabViewModel tab, Func<Task> load)
    {
        foreach (var t in Tabs) t.IsActive = ReferenceEquals(t, tab);
        await load();
    }

    /// <summary>填充行集合并更新状态文本</summary>
    protected void SetRows(IEnumerable<MyDataRowViewModel> rows, string? emptyStatus = null)
    {
        Rows.Clear();
        foreach (var r in rows) Rows.Add(r);
        bool empty = Rows.Count == 0;
        if (empty)
        {
            StatusText = emptyStatus ?? Lang.T("common.noData");
            StatusVisible = true;
        }
        else
        {
            StatusVisible = false;
        }
    }

    /// <summary>设置状态文本并清空行（加载中 / 失败 / 未登录）</summary>
    protected void SetStatus(string text)
    {
        Rows.Clear();
        StatusText = text;
        StatusVisible = true;
    }
}

/// <summary>便签详情：列表 + 搜索过滤，点击行打开便签编辑浮窗，行内可删除</summary>
public sealed class StickyDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;
    private readonly Action<Services.StickyRowData, Action> _openEditor;
    private List<Services.StickyRowData> _rows = new();
    private Services.OwnershipContext _ctx = new();

    public StickyDetailViewModel(Services.IMyDataSeam seam, Action<Services.StickyRowData, Action> openEditor)
        : base(Lang.T("sticky.detailsTitle"))
    {
        _seam = seam;
        _openEditor = openEditor;
        _ = LoadAsync();
    }

    /// <summary>当前搜索关键词（窗口 code-behind 用于高亮命中片段）</summary>
    public string? Keyword { get; private set; }

    /// <summary>加载便签并应用当前关键词（同时取一次归属上下文供行内说明使用）</summary>
    public async Task LoadAsync()
    {
        _rows = _seam.LoadStickyRows();
        _ctx = await _seam.LoadOwnershipAsync(_rows.Select(r => r.Panel.ServerId));
        Render();
    }

    /// <summary>应用搜索关键词（窗口的搜索框变化时调用）</summary>
    public void ApplyFilter(string? keyword)
    {
        Keyword = keyword;
        Render();
    }

    /// <summary>重新渲染（删除 / 编辑后调用）</summary>
    public void Render()
    {
        var matched = _rows
            .Where(r => _seam.StickyMatches(r.Note, Keyword))
            .OrderByDescending(r => r.Note.UpdatedAt)
            .ToList();

        SetRows(matched.Select(BuildRow), Keyword != null
            ? Lang.T("sticky.searchNoMatch")
            : Lang.T("settings.noStickyNotesAdd"));
    }

    private MyDataRowViewModel BuildRow(Services.StickyRowData r)
    {
        string sub = Lang.TF("settings.itemUpdatedSummary", r.Location, _seam.OwnershipText(r.Panel, _ctx), r.Note.UpdatedAt);
        var actions = new List<MyDataRowAction>
        {
            new(Lang.T("common.delete"), new RelayCommand(() => Delete(r))),
        };
        return new MyDataRowViewModel(
            _seam.StickyPreview(r.Note),
            sub,
            r.Note.Content.Length > 500 ? r.Note.Content.Substring(0, 500) + "…" : r.Note.Content,
            actions,
            new RelayCommand(() => OpenEditor(r)));
    }

    /// <summary>打开便签编辑浮窗（保存后回写时间戳并刷新）</summary>
    public void OpenEditor(Services.StickyRowData row)
        => _openEditor(row, () =>
        {
            _seam.TouchSticky(row.Note);
            Render();
        });

    /// <summary>删除一条便签</summary>
    public void Delete(Services.StickyRowData row)
    {
        if (!Confirm(Lang.TF("sticky.deleteNoteConfirm", row.Note.Preview))) return;
        _seam.DeleteSticky(row);
        _rows.Remove(row);
        Render();
    }

    /// <summary>删除确认（由窗口接线为 ThemedMessageBox.Confirm）</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;
}

/// <summary>剪贴板收藏详情</summary>
public sealed class ClipboardDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;

    public ClipboardDetailViewModel(Services.IMyDataSeam seam)
        : base(Lang.T("clipboard.detailsTitle"))
    {
        _seam = seam;
        _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        var rows = _seam.LoadClipboardRows();
        var ctx = await _seam.LoadOwnershipAsync(rows.Select(r => r.Panel.ServerId));

        SetRows(rows.OrderByDescending(r => r.Item.SavedAt).Select(r =>
        {
            string preview = r.Item.Content
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? Lang.T("sticky.empty");
            if (preview.Length > 60) preview = preview.Substring(0, 60) + "…";
            string sub = $"{r.Item.ContentType} · {r.Location} · {_seam.OwnershipText(r.Panel, ctx)} · " +
                         Lang.TF("settings.savedAtTime", r.Item.SavedAt.ToString("yyyy-MM-dd HH:mm"));
            return new MyDataRowViewModel(preview, sub,
                r.Item.Content.Length > 500 ? r.Item.Content.Substring(0, 500) + "…" : r.Item.Content);
        }), Lang.T("settings.noClipboardFavoritesAdd"));
    }
}

/// <summary>每日活跃详情（云端数据；未登录 / 后端不可达各有提示）</summary>
public sealed class DailyActivityDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;

    public DailyActivityDetailViewModel(Services.IMyDataSeam seam)
        : base(Lang.T("settings.dailyActivityDetails"))
    {
        _seam = seam;
        _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        SetStatus(Lang.T("settings.loadingData"));
        var rows = await _seam.LoadDailyActivityRowsAsync();
        if (rows == null)
        {
            SetStatus(Lang.T("settings.notLoggedInDaily"));
            return;
        }
        if (rows.Count == 0)
        {
            SetStatus(Lang.T("settings.noDailyActivityRecords"));
            return;
        }
        SetRows(rows.Select(r => new MyDataRowViewModel(r.Type,
            Lang.TF("settings.usageSummary", r.Scope, _seam.FormatNum(r.Today), _seam.FormatNum(r.Week), _seam.FormatNum(r.Month)))));
    }
}

/// <summary>待办详情（未勾选在前，创建时间倒序）</summary>
public sealed class TodoDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;

    public TodoDetailViewModel(Services.IMyDataSeam seam)
        : base(Lang.T("todo.detailsTitle"))
    {
        _seam = seam;
        _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        var rows = _seam.LoadTodoRows();
        var ctx = await _seam.LoadOwnershipAsync(rows.Select(r => r.Panel.ServerId));

        SetRows(rows
            .OrderBy(r => r.Todo.IsDone)
            .ThenByDescending(r => r.Todo.CreatedAt)
            .Select(r =>
            {
                string sub = Lang.TF("settings.itemCreatedSummary", r.Location, _seam.OwnershipText(r.Panel, ctx), r.Todo.CreatedAt);
                if (r.Todo.DueTime != null)
                    sub += " · " + Lang.TF("settings.dueAtTime", r.Todo.DueTime.Value.ToString("MM-dd HH:mm"));
                return new MyDataRowViewModel(r.Todo.Text, sub,
                    string.IsNullOrEmpty(r.Todo.Description) ? null : r.Todo.Description,
                    null, null, r.Todo.IsDone, showCheckIcon: true);
            }), Lang.T("settings.noTodosAddThe"));
    }
}

/// <summary>数据变量详情：本地定义 + 本地变量集（可删）+ 云端变量集（可删）</summary>
public sealed class VariableDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;

    public VariableDetailViewModel(Services.IMyDataSeam seam, Func<bool> showCreateSetDialog)
        : base(Lang.T("settings.dataVariableDetails"))
    {
        _seam = seam;
        ShowCreateSetDialog = showCreateSetDialog;
        SetTopAction(Lang.T("settings.createVariableSetButton"), new RelayCommand(() =>
        {
            if (ShowCreateSetDialog()) Load();
        }));
        Load();
    }

    /// <summary>弹出「创建变量集」窗口（由窗口接线；返回是否创建成功）</summary>
    public Func<bool> ShowCreateSetDialog { get; set; }

    /// <summary>删除确认</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;

    /// <summary>失败提示</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    /// <summary>重新加载整个详情（本地变量 + 变量集 + 云端变量集）</summary>
    public void Load()
    {
        _ = LoadCoreAsync();
    }

    private async Task LoadCoreAsync()
    {
        var rows = new List<MyDataRowViewModel>();

        // 本地变量集
        foreach (var set in _seam.LoadVariableSets())
            rows.Add(BuildSetRow(set, isRemote: false));

        // 云端登记的变量集（其他设备 / 团队成员创建）
        await _seam.PullRemoteVariableSetsAsync();
        foreach (var (set, _) in _seam.RemoteVariableSets())
            rows.Add(BuildSetRow(set, isRemote: true));

        // 本地定义的变量
        var local = _seam.LoadVariableRows();
        var ctx = await _seam.LoadOwnershipAsync(local.Select(v => v.Panel?.ServerId));
        foreach (var v in local)
        {
            string scope = string.IsNullOrEmpty(v.Item.TeamId)
                ? Lang.T("common.personal")
                : Lang.TF("settings.teamNamed", v.Item.TeamName ?? v.Item.TeamId);
            var sub = new List<string> { scope, Lang.TF("settings.fromNamedLabel", v.Item.Label), v.Location };
            if (v.Panel != null)
            {
                string extra = _seam.ShareCreatorText(v.Panel, ctx);
                if (!string.IsNullOrEmpty(extra)) sub.Add(extra);
            }
            sub.Add(Lang.TF("settings.currentValueLabel", string.IsNullOrEmpty(v.Item.Value) ? "--" : v.Item.Value));
            rows.Add(new MyDataRowViewModel(v.Item.VarKey!, string.Join(" · ", sub)));
        }

        SetRows(rows, Lang.T("settings.noLocalVariableDefinitions"));
    }

    private MyDataRowViewModel BuildSetRow(VariableSet set, bool isRemote)
    {
        var sub = new List<string>
        {
            string.IsNullOrEmpty(set.TeamId) ? Lang.T("common.personal") : Lang.TF("settings.teamNamed", set.TeamName ?? set.TeamId),
            _seam.VariableSetOpName(set.Op),
        };
        if (set.SourceKeys.Count > 0) sub.Add(Lang.TF("settings.checkedCount", set.SourceKeys.Count));
        if (!string.IsNullOrWhiteSpace(set.Pattern)) sub.Add(Lang.TF("settings.wildcardLabel", set.Pattern));
        string? value = _seam.VariableSetValue(set);
        sub.Add(Lang.TF("settings.currentValueLabel", string.IsNullOrEmpty(value) ? "--" : value));

        var actions = new List<MyDataRowAction>
        {
            new(Lang.T("common.delete"), new RelayCommand(() => _ = DeleteSetAsync(set, isRemote))),
        };
        return new MyDataRowViewModel(set.VarKey, string.Join(" · ", sub),
            set.SourceKeys.Count > 0 ? string.Join("\n", set.SourceKeys) : null, actions);
    }

    private async Task DeleteSetAsync(VariableSet set, bool isRemote)
    {
        if (!Confirm(Lang.TF(isRemote ? "settings.deleteCloudVariableSet" : "settings.deleteVariableSet", set.VarKey))) return;

        if (isRemote)
        {
            bool ok = await _seam.DeleteRemoteVariableSetAsync(set);
            if (!ok)
            {
                Alert(Lang.T("settings.deletionFailedPleaseTry"), Lang.T("common.notice"), true);
                return;
            }
            Load();
            return;
        }

        _seam.DeleteLocalVariableSet(set);
        Load();
    }
}

/// <summary>每日屏幕时长详情：四档粒度（时 / 日 / 月 / 年），按时间桶与应用明细渲染</summary>
public sealed class ScreenTimeDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;

    public ScreenTimeDetailViewModel(Services.IMyDataSeam seam)
        : base(Lang.T("settings.dailyScreenTimeDetails"))
    {
        _seam = seam;

        Tabs.Add(new MyDataTabViewModel(this, Lang.T("common.hours"),
            () => RenderAsync("hour", DateTime.Today, null)));
        Tabs.Add(new MyDataTabViewModel(this, Lang.T("common.sun"),
            () => RenderAsync("day", DateTime.Today.AddDays(-29), null)));
        Tabs.Add(new MyDataTabViewModel(this, Lang.T("common.month"),
            () => RenderAsync("month", new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-11), null)));
        Tabs.Add(new MyDataTabViewModel(this, Lang.T("common.year"),
            () => RenderAsync("year", null, null)));

        _ = ActivateTabAsync(Tabs[0], () => RenderAsync("hour", DateTime.Today, null));
    }

    /// <summary>按粒度渲染</summary>
    public async Task RenderAsync(string granularity, DateTime? from, DateTime? to)
    {
        SetStatus(Lang.T("settings.calculating"));
        List<Services.ScreenTimeRowData> rows;
        try
        {
            rows = await _seam.LoadScreenTimeAsync(granularity, from, to);
        }
        catch
        {
            SetStatus(Lang.T("settings.readScreenTimeFailed"));
            return;
        }

        if (rows.Count == 0)
        {
            SetStatus(Lang.T("settings.noScreenTimeRecords"));
            return;
        }

        var allApps = rows
            .SelectMany(r => r.Apps)
            .GroupBy(a => a.Process)
            .OrderByDescending(g => g.Sum(a => a.Duration.TotalSeconds))
            .Select(g => (Process: g.Key, Total: TimeSpan.FromSeconds(g.Sum(a => a.Duration.TotalSeconds))))
            .ToList();
        var grandTotal = TimeSpan.FromSeconds(rows.Sum(r => r.Total.TotalSeconds));
        string rangeLabel = granularity switch
        {
            "hour" => DateTime.Today.ToString("MM-dd"),
            "day" => $"{from:MM-dd} ~ {DateTime.Today:MM-dd}",
            "month" => $"{from:yyyy-MM} ~ {DateTime.Today:yyyy-MM}",
            _ => Lang.T("settings.allYears"),
        };

        var result = new List<MyDataRowViewModel>
        {
            new(Lang.TF("common.totalValue", _seam.FormatDuration(grandTotal)),
                Lang.TF("settings.screenTimeSummaryLine", rangeLabel, rows.Count, PeriodUnitName(granularity), allApps.Count),
                string.Join("\n", allApps.Select(a => $"{a.Process}：{_seam.FormatDuration(a.Total)}"))),
        };

        foreach (var r in rows)
        {
            string label = granularity == "year" ? Lang.TF("settings.sym535c", r.Period) : r.Period;
            string sub = $"{_seam.FormatDuration(r.Total)} · Top：" + string.Join("，",
                r.Apps.Take(3).Select(a => $"{a.Process} {_seam.FormatDuration(a.Duration)}"));
            string tip = string.Join("\n", r.Apps.Select(a => $"{a.Process}：{_seam.FormatDuration(a.Duration)}"));
            result.Add(new MyDataRowViewModel(label, sub, tip));
        }
        SetRows(result);
    }

    private string PeriodUnitName(string granularity) => granularity switch
    {
        "hour" => Lang.T("common.hours"),
        "day" => Lang.T("common.days"),
        "month" => Lang.T("common.month"),
        _ => Lang.T("common.year"),
    };
}
