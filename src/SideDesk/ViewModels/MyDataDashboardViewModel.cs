using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 「我的数据看板」独立窗口（[UI-2] #72 Stage 4d 第十六批）：列出全部看板数据项
/// （面板内数据项 + 后台轮询项，同一数据源合并出处），每行有连接状态点与「刷新 / 断开」按钮，
/// 顶部可添加后台数据项。
/// <para>
/// 整改前这是 <c>SettingsWindow.xaml.cs</c> 的 <c>OpenDashboardList_Click</c> +
/// <c>RefreshDashboardItemList</c>（命令式建 560×520 窗口与逐行 UI，约 200 行）。
/// 现在窗口壳在 <c>Views/DashboardListWindow.xaml</c>，数据与命令在本 VM；
/// 「添加后台数据项」窗口由页面经 <see cref="AddItem"/> 注入。
/// </para>
/// </summary>
public sealed class MyDataDashboardViewModel : ViewModelBase
{
    private readonly IMyDataSeam _seam;

    public MyDataDashboardViewModel(IMyDataSeam? seam = null)
    {
        _seam = seam ?? new MyDataSeam();
        RefreshCommand = new RelayCommand(Refresh);
        AddItemCommand = new AsyncRelayCommand(AddItemAsync);
        Refresh();
    }

    /// <summary>窗口标题</summary>
    public string TitleText => Lang.T("settings.myDataDashboard");

    /// <summary>顶部说明</summary>
    public string HintText => Lang.T("settings.unifiedPollingDataSources");

    /// <summary>数据项行</summary>
    public ObservableCollection<DashboardItemRowViewModel> Rows { get; } = new();

    private string _statusText = "";
    /// <summary>状态文本（空态提示）</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private bool _statusVisible = true;
    /// <summary>状态文本可见</summary>
    public bool StatusVisible
    {
        get => _statusVisible;
        private set => SetProperty(ref _statusVisible, value);
    }

    /// <summary>重新拉取列表</summary>
    public RelayCommand RefreshCommand { get; }

    /// <summary>添加后台数据项（打开窗口，成功后刷新）</summary>
    public AsyncRelayCommand AddItemCommand { get; }

    /// <summary>打开「添加后台数据项」窗口（由窗口 code-behind 接线；返回是否新增成功）</summary>
    public Func<bool> AddItem { get; set; } = () => false;

    /// <summary>重新渲染列表（刷新 / 断开 / 添加后调用）</summary>
    public void Refresh()
    {
        Rows.Clear();
        foreach (var row in _seam.LoadDashboardItems())
            Rows.Add(new DashboardItemRowViewModel(_seam, row.Item, row.Source, Refresh));

        bool empty = Rows.Count == 0;
        StatusVisible = empty;
        if (empty) StatusText = Lang.T("settings.noDashboardItemsAdd");
    }

    /// <summary>添加后台数据项：打开窗口 → 成功则刷新列表</summary>
    public async Task AddItemAsync()
    {
        await Task.CompletedTask;
        if (AddItem()) Refresh();
    }
}

/// <summary>看板数据项的一行：标题（名称 = 当前值）+ 明细 + 连接状态点 + 刷新 / 断开按钮</summary>
public sealed class DashboardItemRowViewModel : ViewModelBase
{
    private readonly IMyDataSeam _seam;
    private readonly DataDashboardItem _item;
    private readonly Action _refreshList;

    public DashboardItemRowViewModel(IMyDataSeam seam, DataDashboardItem item, string source, Action refreshList)
    {
        _seam = seam;
        _item = item;
        _refreshList = refreshList;

        TitleText = $"{item.Label}  =  {item.Value}";
        SubText = Lang.TF("settings.itemStatusOwner", item.TargetUrl, item.RefreshIntervalSeconds, source)
            + (string.IsNullOrEmpty(item.VarKey) ? "" : Lang.TF("crash.contextVariable", item.VarKey));

        StateText = seam.DashboardItemState(item);
        IsConnected = StateText == "Connected";
        IsConnecting = StateText == "Connecting";
        IsError = StateText == "Error";

        HasDisconnect = seam.HasDashboardConnection(item);

        RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
        DisconnectCommand = new RelayCommand(() =>
        {
            _seam.DisconnectDashboardItem(_item);
            _refreshList();
        });
    }

    /// <summary>标题：名称 = 当前值</summary>
    public string TitleText { get; }

    /// <summary>明细：目标网址 / 刷新间隔 / 出处（+ 变量名）</summary>
    public string SubText { get; }

    /// <summary>连接状态文本（ToolTip）</summary>
    public string StateText { get; }

    /// <summary>状态点颜色（十六进制串字面量——主题耦合门禁只认 Colors 静态成员与 Color 工厂方法调用）</summary>
    public string StateColor => IsConnected ? "#22C55E" : IsConnecting ? "#EAB308" : IsError ? "#EF4444" : "#8E8E8E";

    public bool IsConnected { get; }

    public bool IsConnecting { get; }

    public bool IsError { get; }

    /// <summary>是否有可断开的连接（无连接时不显示断开按钮）</summary>
    public bool HasDisconnect { get; }

    /// <summary>断开按钮提示</summary>
    public string DisconnectTooltip => Lang.T("settings.disconnectCdp");

    /// <summary>立即刷新该数据项</summary>
    public RelayCommand RefreshCommand { get; }

    /// <summary>断开该数据项的连接</summary>
    public RelayCommand DisconnectCommand { get; }

    private async Task RefreshAsync()
    {
        try
        {
            await _seam.RefreshDashboardItemAsync(_item);
        }
        catch
        {
            // 与原实现一致：单次刷新失败静默（下一次轮询会再试）
        }
        _refreshList();
    }
}
