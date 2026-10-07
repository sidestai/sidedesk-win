using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.Services.Market;

namespace SideDesk.ViewModels;

/// <summary>
/// Agent 工具市场行视图模型：语义属性驱动 UI（不暴露颜色）。
/// 主按钮三态：已安装（禁用）/ npm 条目「安装」（确认框展示真实命令）/ manual 条目「查看官网」。
/// </summary>
public sealed class AgentToolMarketRowViewModel : ViewModelBase
{
    private bool _isBusy;
    private bool _isInstalled;

    public AgentToolMarketRowViewModel(AgentToolMarketCatalogEntry entry, bool isInstalled)
    {
        Entry = entry;
        _isInstalled = isInstalled;

        DisplayName = entry.DisplayName;
        Description = entry.DisplayDescription;
        Meta = BuildMeta(entry);
    }

    public AgentToolMarketCatalogEntry Entry { get; }

    public string DisplayName { get; }
    public string Description { get; }
    public bool HasDescription => !string.IsNullOrEmpty(Description);

    /// <summary>厂商 | 接入通道 行</summary>
    public string Meta { get; }

    /// <summary>npm 条目才可执行安装；manual 条目主按钮转为官网引导</summary>
    public bool CanInstall => Entry.Install.IsNpm;

    /// <summary>本机已装（PATH 探测或安装成功后置位）</summary>
    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (!SetProperty(ref _isInstalled, value)) return;
            OnPropertyChanged(nameof(ActionText));
        }
    }

    /// <summary>主按钮文案：已安装 / 安装 / 查看官网（「安装」复用插件市场键）</summary>
    public string ActionText => IsInstalled
        ? Lang.T("agentMarket.installed")
        : CanInstall ? Lang.T("market.install") : Lang.T("agentMarket.openHomepage");

    /// <summary>安装进行中</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    /// <summary>确认框正文里展示的真实命令（npm 条目才有；manual 条目不弹确认）</summary>
    public string InstallCommand => Entry.Install.DisplayCommand;

    /// <summary>「已接入」徽标：在 gateway AGENTS 注册表中的工具</summary>
    public bool InGatewayRegistry => Entry.InGatewayRegistry;

    private static string BuildMeta(AgentToolMarketCatalogEntry e)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(e.Vendor)) parts.Add(e.Vendor);
        if (e.Channels.Count > 0) parts.Add(string.Join("·", e.Channels));
        return string.Join("  |  ", parts);
    }
}

/// <summary>
/// Agent 工具市场接缝：主 VM 不直接摸 Service / 进程 / 外链，
/// 单测替换替身即可验证浏览/探测/安装分支。
/// </summary>
public interface IAgentToolMarketSeam
{
    Task<AgentToolMarketCatalog> LoadCatalogAsync(bool forceRefresh);
    /// <summary>本机安装探测（PATH 上命中 detectExes）</summary>
    bool DetectInstalled(AgentToolMarketCatalogEntry entry);
    /// <summary>安装 npm 条目；manual 条目不应调用（UI 直接开官网）</summary>
    Task<AgentCliInstaller.InstallResult> InstallAsync(AgentToolMarketCatalogEntry entry);
    /// <summary>用系统默认浏览器打开外链</summary>
    void OpenUrl(string url);
}

/// <summary>Agent 工具市场接缝真实实现</summary>
public sealed class AgentToolMarketSeam : IAgentToolMarketSeam
{
    public Task<AgentToolMarketCatalog> LoadCatalogAsync(bool forceRefresh) =>
        Composition.AppContainer.Resolve<AgentToolMarketService>().LoadCatalogAsync(forceRefresh);

    public bool DetectInstalled(AgentToolMarketCatalogEntry entry) =>
        AgentToolMarketService.DetectInstalled(entry);

    public Task<AgentCliInstaller.InstallResult> InstallAsync(AgentToolMarketCatalogEntry entry) =>
        AgentToolMarketService.InstallAsync(entry);

    public void OpenUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn($"[AgentToolMarket] open url failed: {ex.Message}");
        }
    }
}

/// <summary>
/// Agent 工具市场 ViewModel：目录浏览 + 搜索 + 本机安装探测 + npm 安装/官网引导。
/// 确认框与提示框由 code-behind 注入，保持本类可单测。
/// </summary>
public sealed class AgentToolMarketViewModel : ViewModelBase
{
    private readonly IAgentToolMarketSeam _seam;
    private string _searchText = "";
    private string _statusText = "";
    private bool _isRefreshing;

    public AgentToolMarketViewModel(IAgentToolMarketSeam? seam = null)
    {
        _seam = seam ?? new AgentToolMarketSeam();
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(true));
        ActionCommand = new RelayCommand(p => _ = ActionAsync(p as AgentToolMarketRowViewModel));
        HomepageCommand = new RelayCommand(p => Homepage(p as AgentToolMarketRowViewModel));
    }

    // ==================== 注入回调 ====================

    /// <summary>安装确认框（正文含真实命令）；null 时跳过确认（单测替身路径）</summary>
    public Func<string, string, bool>? Confirm { get; set; }

    /// <summary>提示框</summary>
    public Action<string, string>? ShowMessage { get; set; }

    // ==================== 绑定属性 ====================

    public ObservableCollection<AgentToolMarketRowViewModel> Rows { get; } = new();

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value)) return;
            UpdateRows();
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        set => SetProperty(ref _isRefreshing, value);
    }

    public bool HasRows => Rows.Count > 0;

    // ==================== 命令 ====================

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand ActionCommand { get; }
    public RelayCommand HomepageCommand { get; }

    // ==================== 流程 ====================

    private List<AgentToolMarketCatalogEntry> _allEntries = new();
    private readonly Dictionary<string, bool> _installState = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>加载/刷新目录并重建列表（含本机安装探测）</summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        StatusText = Lang.T("agentMarket.loading");
        try
        {
            var catalog = await _seam.LoadCatalogAsync(force);
            _allEntries = catalog.Tools;

            foreach (var entry in _allEntries)
                _installState[entry.Id] = _seam.DetectInstalled(entry);

            UpdateRows();
            StatusText = Lang.TF("agentMarket.catalogLoaded", Rows.Count);
        }
        catch (Exception ex)
        {
            StatusText = Lang.TF("agentMarket.catalogLoadFailed", ex.Message);
        }
        finally
        {
            IsRefreshing = false;
            OnPropertyChanged(nameof(HasRows));
        }
    }

    private void UpdateRows()
    {
        Rows.Clear();
        foreach (var entry in AgentToolMarketCatalog.Filter(_allEntries, SearchText))
            Rows.Add(new AgentToolMarketRowViewModel(entry, _installState.GetValueOrDefault(entry.Id)));
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>
    /// 主按钮：manual 条目开官网；npm 条目先弹确认（正文含真实命令）再安装。
    /// 安装结果以 InstallResult 为准置位（安装后当前进程 PATH 快照未必刷新，不重探）。
    /// </summary>
    private async Task ActionAsync(AgentToolMarketRowViewModel? row)
    {
        if (row == null || row.IsBusy || row.IsInstalled) return;

        if (!row.CanInstall)
        {
            if (!string.IsNullOrEmpty(row.Entry.Homepage))
                _seam.OpenUrl(row.Entry.Homepage);
            return;
        }

        var command = row.InstallCommand;
        if (Confirm != null && !Confirm(Lang.TF("agentMarket.confirmInstallBody", command), Lang.T("agentMarket.confirmInstallTitle")))
            return;

        row.IsBusy = true;
        try
        {
            var result = await _seam.InstallAsync(row.Entry);
            if (result.IsNoNpm)
            {
                StatusText = Lang.T("agentMarket.noNpm");
                ShowMessage?.Invoke(Lang.T("market.install"), Lang.T("agentMarket.noNpm"));
                return;
            }

            if (result.Ok)
            {
                row.IsInstalled = true;
                _installState[row.Entry.Id] = true;
                StatusText = Lang.TF("agentMarket.installSuccess", row.DisplayName);
                ShowMessage?.Invoke(Lang.T("market.install"),
                    Lang.TF("agentMarket.installSuccess", row.DisplayName));
            }
            else
            {
                var detail = string.IsNullOrEmpty(result.OutputTail) ? result.Command : result.OutputTail;
                StatusText = Lang.TF("agent.install.failed", result.ExitCode, detail);
                ShowMessage?.Invoke(Lang.T("market.install"),
                    Lang.TF("agent.install.failed", result.ExitCode, detail));
            }
        }
        finally
        {
            row.IsBusy = false;
        }
    }

    /// <summary>官网按钮（Ghost）：外链由接缝打开；无官网条目（workbuddy 等）点击无事发生</summary>
    private void Homepage(AgentToolMarketRowViewModel? row)
    {
        if (row == null || string.IsNullOrEmpty(row.Entry.Homepage)) return;
        _seam.OpenUrl(row.Entry.Homepage);
    }
}
