using System;
using System.Collections.ObjectModel;
using System.Linq;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-我的数据页（[UI-2] #72 Stage 4d 第十六批）：七类数据的概述卡片
/// （便签 / 剪贴板 / 每日活跃 / 数据变量 / 待办 / 每日屏幕时长 / 笔记），点击卡片打开对应详情窗口，
/// 底部另有「查看我的数据看板」入口。
/// <para>
/// 整改前这些卡片由 <c>SettingsWindow.MyData.cs</c> 的 <c>BuildMyDataCards</c> 命令式搭建、
/// 摘要由 <c>UpdateMyDataCards</c> 逐项写入 <c>Dictionary&lt;string, TextBlock&gt;</c>，
/// 零测试覆盖。现在数据经 <see cref="IMyDataSeam"/> 注入替身，卡片与摘要都在本 VM，
/// 打开详情窗口与看板窗口经属性注入。
/// </para>
/// <para>
/// 有意差异：卡片图标（原为 📝📋🔥🔣✅⏱ 六个 emoji）按红线 10 改为 SVG 路径数据，由 XAML 的 Path 呈现。
/// </para>
/// </summary>
public sealed class MyDataSettingsViewModel : ViewModelBase
{
    private readonly IMyDataSeam _seam;

    public MyDataSettingsViewModel(IMyDataSeam? seam = null)
    {
        _seam = seam ?? new MyDataSeam();

        Cards.Add(new MyDataCardViewModel(this, "sticky", Lang.T("common.stickyNotes"),
            "M2,2 L9.4,2 L9.4,6.4 L6.4,9.4 L2,9.4 Z M9.4,6.4 L6.4,6.4 L6.4,9.4"));
        Cards.Add(new MyDataCardViewModel(this, "clipboard", Lang.T("common.clipboard"),
            "M3,2.6 L9,2.6 L9,10.4 L3,10.4 Z M5,2.6 L5,1.4 L7,1.4 L7,2.6"));
        Cards.Add(new MyDataCardViewModel(this, "daily", Lang.T("common.dailyActivity"),
            "M6,10.8 C3.6,10.8 2.6,9.1 2.6,7.6 C2.6,5.9 4,4.7 4.6,3 C5.6,4.2 6,5.2 6,6 C6.8,5.2 7,4.4 7,3.6 C8.6,5 9.4,6.4 9.4,8 C9.4,9.7 8.2,10.8 6,10.8 Z"));
        Cards.Add(new MyDataCardViewModel(this, "variable", Lang.T("common.dataVariables"),
            "M4.2,2 L3.2,10 M8.2,2 L7.2,10 M2,4.6 L9.6,4.6 M1.6,7.4 L9.2,7.4"));
        Cards.Add(new MyDataCardViewModel(this, "todo", "TODO",
            "M2.2,2.2 L9.8,2.2 L9.8,9.8 L2.2,9.8 Z M4.2,6.2 L5.6,7.6 L8.2,4.6"));
        Cards.Add(new MyDataCardViewModel(this, "screentime", Lang.T("common.dailyScreenTime"),
            "M6,1.6 A4.4,4.4 0 1,1 5.99,1.6 M6,3.6 L6,6.2 L8,7.6"));
        Cards.Add(new MyDataCardViewModel(this, "notes", Lang.T("common.notes"),
            "M3,1.8 L9,1.8 L9,10.2 L3,10.2 Z M4.4,4.2 L7.6,4.2 M4.4,6 L7.6,6 M4.4,7.8 L6.4,7.8"));

        OpenDashboardCommand = new RelayCommand(() => OpenDashboard());

        Refresh();
    }

    // ==================== 注入的宿主能力（由页面 code-behind 接线） ====================

    /// <summary>打开某类详情窗口（参数为卡片 kind：sticky / clipboard / daily / variable / todo / screentime）</summary>
    public Action<string> OpenDetail { get; set; } = _ => { };

    /// <summary>打开「我的数据看板」独立窗口</summary>
    public Action OpenDashboard { get; set; } = () => { };

    // ==================== 卡片 ====================

    /// <summary>七张概述卡片</summary>
    public ObservableCollection<MyDataCardViewModel> Cards { get; } = new();

    /// <summary>打开「我的数据看板」入口</summary>
    public RelayCommand OpenDashboardCommand { get; }

    // ==================== 加载 ====================

    /// <summary>切换到本页时调用：重算六张卡片摘要</summary>
    public void OnPageShown() => Refresh();

    /// <summary>按当前数据重算全部卡片摘要（等价于整改前的 UpdateMyDataCards）</summary>
    public void Refresh()
    {
        var s = _seam.CollectSummary();

        CardOf("sticky").Summary = s.StickyCount == 0
            ? Lang.T("settings.noStickyNotes")
            : Lang.TF("settings.templatesSummary", s.StickyCount, s.StickyLatest);

        CardOf("clipboard").Summary = s.ClipboardCount == 0
            ? Lang.T("settings.noFavorites")
            : Lang.TF("settings.favoritesSummary", s.ClipboardCount, s.ClipboardLatest);

        // 每日活跃（云端数据；概述仅读本地缓存，不发起请求）
        CardOf("daily").Summary = !s.LoggedIn
            ? Lang.T("settings.notLoggedInData")
            : s.PomodoroToday != null
                ? Lang.TF("settings.cloudRecordsPomodorosToday", _seam.FormatNum(s.PomodoroToday.Value))
                : Lang.T("settings.cloudRecordsClickFor");

        CardOf("variable").Summary = s.LocalVarCount + s.VariableSetCount == 0
            ? Lang.T("settings.noVariableDefinitions")
            : Lang.TF("settings.variablesInBackground", s.LocalVarCount + s.VariableSetCount, s.BackgroundVarCount);

        CardOf("todo").Summary = s.TodoPending + s.TodoDone == 0
            ? Lang.T("settings.noTodos")
            : Lang.TF("todo.pendingCompletedSummary", s.TodoPending, s.TodoDone);

        CardOf("screentime").Summary = s.ScreenTimeText;

        CardOf("notes").Summary = s.NotesCount == 0
            ? Lang.T("settings.noNotes")
            : Lang.TF("settings.templatesSummary", s.NotesCount, s.NotesLatest);
    }

    private MyDataCardViewModel CardOf(string kind)
        => Cards.First(c => c.Kind == kind);

    // ==================== 详情窗口 VM 工厂（页面复用同一宿主能力） ====================

    /// <summary>
    /// 创建某类详情窗口的 VM。便签详情需要页面提供「打开便签编辑浮窗」的方式，
    /// 笔记详情需要页面提供「打开笔记编辑浮窗」的方式，变量详情需要页面提供「创建变量集」窗口，故经参数注入。
    /// </summary>
    public MyDataDetailViewModelBase CreateDetail(string kind, Action<StickyRowData, Action> openStickyEditor, Func<bool> showCreateSetDialog, Action<NoteRowData, Action>? openNoteEditor = null)
        => kind switch
        {
            "sticky" => new StickyDetailViewModel(_seam, openStickyEditor),
            "clipboard" => new ClipboardDetailViewModel(_seam),
            "daily" => new DailyActivityDetailViewModel(_seam),
            "variable" => new VariableDetailViewModel(_seam, showCreateSetDialog),
            "todo" => new TodoDetailViewModel(_seam),
            "screentime" => new ScreenTimeDetailViewModel(_seam),
            "notes" => new NotesDetailViewModel(_seam, openNoteEditor ?? ((_, _) => { })),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知的详情类型"),
        };

    /// <summary>创建「我的数据看板」窗口 VM（页面复用同一宿主能力；同时记住它以便外部刷新）</summary>
    public MyDataDashboardViewModel CreateDashboard()
    {
        _openDashboard = new MyDataDashboardViewModel(_seam);
        return _openDashboard;
    }

    private MyDataDashboardViewModel? _openDashboard;

    /// <summary>
    /// 已打开的看板窗口若存在则刷新列表（宿主 <c>RefreshDashboardViews</c> 在外部数据变更时调用，
    /// 例如 Chrome 扩展经 WS 添加看板）。
    /// </summary>
    public void RefreshDashboardIfOpen() => _openDashboard?.Refresh();
}

/// <summary>概述页的一张卡片：图标（SVG 路径）+ 标题 + 摘要，点击打开对应详情窗口</summary>
public sealed class MyDataCardViewModel : ViewModelBase
{
    public MyDataCardViewModel(MyDataSettingsViewModel owner, string kind, string title, string iconData)
    {
        Kind = kind;
        Title = title;
        IconData = iconData;
        OpenCommand = new RelayCommand(() => owner.OpenDetail(Kind));
    }

    /// <summary>卡片类型（sticky / clipboard / daily / variable / todo / screentime）</summary>
    public string Kind { get; }

    /// <summary>卡片标题</summary>
    public string Title { get; }

    /// <summary>图标路径数据（SVG，随主题填色）</summary>
    public string IconData { get; }

    private string _summary = "";
    /// <summary>摘要文本（每次进页面重算）</summary>
    public string Summary
    {
        get => _summary;
        set => SetProperty(ref _summary, value);
    }

    /// <summary>点击卡片打开详情</summary>
    public RelayCommand OpenCommand { get; }
}
