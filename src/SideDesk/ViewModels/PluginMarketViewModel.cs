using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services.Plugins;

namespace SideDesk.ViewModels;

/// <summary>
/// 插件市场行视图模型：语义属性驱动 UI 徽标/按钮（不暴露颜色）。
/// </summary>
public sealed class PluginMarketRowViewModel : ViewModelBase
{
    private bool _isBusy;
    private bool _isEnabled;

    public PluginMarketRowViewModel(PluginMarketCatalogEntry entry, string? installedVersion, string hostVersion, bool isEnabled)
    {
        Entry = entry;
        InstalledVersion = installedVersion;
        State = PluginMarketCatalog.ComputeState(entry, installedVersion, hostVersion);
        _isEnabled = isEnabled;

        DisplayName = entry.DisplayName;
        Description = entry.DisplayDescription;
        Meta = "v" + entry.Version + "  |  " + entry.Id + "  |  "
            + (string.IsNullOrEmpty(entry.Author) ? Lang.T("settings.unknownAuthor") : entry.Author);
    }

    public PluginMarketCatalogEntry Entry { get; }
    public string? InstalledVersion { get; }
    public PluginMarketState State { get; }

    public string DisplayName { get; }
    public string Description { get; }
    public string Meta { get; }
    public bool HasDescription => !string.IsNullOrEmpty(Description);

    /// <summary>是否已安装（含可更新）</summary>
    public bool IsInstalled => !string.IsNullOrEmpty(InstalledVersion);

    public bool IsUpdateAvailable => State == PluginMarketState.UpdateAvailable;
    public bool IsHostTooOld => State == PluginMarketState.HostTooOld;
    public bool CanInstall => State == PluginMarketState.Installable;
    public bool CanUpdate => State == PluginMarketState.UpdateAvailable;

    /// <summary>主按钮文案：安装 / 更新 / 已是最新</summary>
    public string ActionText => State switch
    {
        PluginMarketState.Installable => Lang.T("market.install"),
        PluginMarketState.UpdateAvailable => Lang.T("market.update"),
        PluginMarketState.UpToDate => Lang.T("market.upToDate"),
        PluginMarketState.HostTooOld => Lang.T("market.hostTooOldBadge"),
        _ => ""
    };

    /// <summary>状态徽标文案</summary>
    public string StatusText => State switch
    {
        PluginMarketState.UpdateAvailable => Lang.T("market.updateAvailable"),
        PluginMarketState.UpToDate => Lang.T("market.upToDate"),
        PluginMarketState.HostTooOld => Lang.T("market.hostTooOldBadge"),
        PluginMarketState.Installable => Lang.T("market.installable"),
        _ => ""
    };

    /// <summary>按钮是否可点击</summary>
    public bool CanAct => State is PluginMarketState.Installable or PluginMarketState.UpdateAvailable;

    /// <summary>安装/更新进行中</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    /// <summary>已装插件启用开关</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (!SetProperty(ref _isEnabled, value)) return;
            EnabledChanged?.Invoke(this, value);
        }
    }

    /// <summary>开关变化回调，由主 VM 注入</summary>
    internal Action<PluginMarketRowViewModel, bool>? EnabledChanged { get; set; }
}

/// <summary>
/// 插件市场接缝：主 VM 不直接摸 PluginMarketService / PluginLoaderService / AppSettings，
/// 单测替换替身即可验证浏览/安装/卸载/启停分支。
/// </summary>
public interface IPluginMarketSeam
{
    Task<PluginMarketCatalog> LoadCatalogAsync(bool forceRefresh);
    Task<PluginMarketService.InstallOutcome> InstallAsync(PluginMarketCatalogEntry entry, IProgress<double>? progress);
    List<PluginConfig> ScanInstalled();
    void Uninstall(string id);
    void SetEnabled(string id, bool enabled);
    HashSet<string> DisabledIds();
    string HostVersion { get; }
}

/// <summary>插件市场接缝真实实现</summary>
public sealed class PluginMarketSeam : IPluginMarketSeam
{
    private static Settings AppSettings => ((App)System.Windows.Application.Current).AppSettings;

    public Task<PluginMarketCatalog> LoadCatalogAsync(bool forceRefresh) =>
        Composition.AppContainer.Resolve<PluginMarketService>().LoadCatalogAsync(forceRefresh);

    public Task<PluginMarketService.InstallOutcome> InstallAsync(PluginMarketCatalogEntry entry, IProgress<double>? progress) =>
        Composition.AppContainer.Resolve<PluginMarketService>().InstallAsync(entry, progress);

    public List<PluginConfig> ScanInstalled() =>
        Composition.AppContainer.Resolve<PluginLoaderService>().ScanAllPluginConfigs();

    public void Uninstall(string id)
    {
        try
        {
            var configs = ScanInstalled();
            var cfg = configs.FirstOrDefault(c => c.Id == id);
            Composition.AppContainer.Resolve<PluginLoaderService>().UnloadPlugin(id);
            if (cfg?.SourceDirectory != null && System.IO.Directory.Exists(cfg.SourceDirectory))
                System.IO.Directory.Delete(cfg.SourceDirectory, true);
        }
        catch { }
    }

    public void SetEnabled(string id, bool enabled)
    {
        var disabled = AppSettings.DisabledPlugins;
        if (enabled) disabled.Remove(id);
        else disabled.Add(id);
        AppSettings.Save();
        var loader = Composition.AppContainer.Resolve<PluginLoaderService>();
        loader.UnloadAll();
        loader.LoadAllPlugins(disabled);
    }

    public HashSet<string> DisabledIds() => AppSettings.DisabledPlugins;

    public string HostVersion => PluginHostInfo.HostVersion;
}

/// <summary>
/// 插件市场 ViewModel：目录浏览 + 搜索过滤 + 安装/更新 + 卸载 + 启停。
/// 确认框/提示框/进度回调由 code-behind 注入，保持本类可单测。
/// </summary>
public sealed class PluginMarketViewModel : ViewModelBase
{
    private readonly IPluginMarketSeam _seam;
    private string _searchText = "";
    private string _statusText = "";
    private bool _isRefreshing;

    public PluginMarketViewModel(IPluginMarketSeam? seam = null)
    {
        _seam = seam ?? new PluginMarketSeam();
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(true));
        InstallOrUpdateCommand = new AsyncRelayCommand(p => InstallOrUpdateAsync(p as PluginMarketRowViewModel));
        UninstallCommand = new RelayCommand(p => Uninstall(p as PluginMarketRowViewModel));
    }

    // ==================== 注入回调 ====================

    /// <summary>确认框：返回 true 表示用户同意</summary>
    public Func<string, string, bool>? Confirm { get; set; }

    /// <summary>提示框</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>安装/卸载后刷新宿主插件列表</summary>
    public Action? RefreshHostPluginList { get; set; }

    // ==================== 绑定属性 ====================

    public ObservableCollection<PluginMarketRowViewModel> Rows { get; } = new();

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value)) return;
            ApplyFilter();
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
    public AsyncRelayCommand InstallOrUpdateCommand { get; }
    public RelayCommand UninstallCommand { get; }

    // ==================== 流程 ====================

    private List<PluginMarketRowViewModel> _allRows = new();

    /// <summary>加载/刷新目录并重建列表</summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        StatusText = Lang.T("market.loadingPlugins");
        try
        {
            var catalog = await _seam.LoadCatalogAsync(force);
            var installed = _seam.ScanInstalled();
            var disabled = _seam.DisabledIds();
            var hostVer = _seam.HostVersion;

            var rows = catalog.Plugins.Select(e =>
            {
                var cfg = installed.FirstOrDefault(c => c.Id == e.Id);
                var row = new PluginMarketRowViewModel(e, cfg?.Version, hostVer,
                    cfg != null && !disabled.Contains(e.Id));
                row.EnabledChanged = OnEnabledChanged;
                return row;
            }).ToList();

            _allRows = rows;
            ApplyFilter();
            StatusText = Lang.TF("market.catalogLoaded", Rows.Count);
        }
        catch (Exception ex)
        {
            StatusText = Lang.TF("market.catalogLoadFailed", ex.Message);
        }
        finally
        {
            IsRefreshing = false;
            OnPropertyChanged(nameof(HasRows));
        }
    }

    private void ApplyFilter()
    {
        var kw = SearchText?.Trim();
        var filtered = string.IsNullOrEmpty(kw)
            ? _allRows
            : _allRows.Where(r => Matches(r, kw!)).ToList();

        Rows.Clear();
        foreach (var r in filtered) Rows.Add(r);
        OnPropertyChanged(nameof(HasRows));
    }

    private static bool Matches(PluginMarketRowViewModel row, string kw) =>
        Contains(row.DisplayName, kw) || Contains(row.Entry.Id, kw)
        || Contains(row.Entry.Author, kw) || Contains(row.Description, kw);

    private static bool Contains(string? s, string kw) =>
        !string.IsNullOrEmpty(s) && s.Contains(kw, StringComparison.OrdinalIgnoreCase);

    private void OnEnabledChanged(PluginMarketRowViewModel row, bool enabled)
        => _seam.SetEnabled(row.Entry.Id, enabled);

    /// <summary>安装或更新指定行（权限确认 → 下载校验安装 → 提示 → 刷新）</summary>
    public async Task InstallOrUpdateAsync(PluginMarketRowViewModel? row)
    {
        if (row == null || row.IsBusy || !row.CanAct) return;

        // 权限确认：permissions 非空时下载前展示给用户
        if (row.Entry.Permissions is { Count: > 0 })
        {
            var permList = string.Join("、", row.Entry.Permissions);
            var msg = Lang.TF("market.permissionsConfirmBody", row.DisplayName, permList);
            if (Confirm?.Invoke(msg, Lang.T("market.permissionsConfirmTitle")) != true)
                return;
        }

        row.IsBusy = true;
        StatusText = Lang.TF("market.installing", row.DisplayName);
        try
        {
            var progress = new Progress<double>(p =>
                StatusText = Lang.TF("market.downloading", row.DisplayName, (int)(p * 100)));
            var result = await _seam.InstallAsync(row.Entry, progress);
            if (result.Ok)
            {
                StatusText = Lang.TF("market.pluginInstalledSuccess", row.DisplayName);
                ShowMessage?.Invoke(Lang.T("market.pluginMarket"),
                    Lang.TF("market.pluginInstalledSuccess", row.DisplayName));
            }
            else
            {
                var errMsg = Lang.T(result.ErrorKey);
                if (!string.IsNullOrEmpty(result.ErrorDetail))
                    errMsg += "：" + result.ErrorDetail;
                StatusText = errMsg;
                ShowMessage?.Invoke(Lang.T("market.pluginMarket"), errMsg);
            }
        }
        catch (Exception ex)
        {
            StatusText = Lang.TF("market.pluginInstallFailed", ex.Message);
        }
        finally
        {
            row.IsBusy = false;
            RefreshHostPluginList?.Invoke();
            await RefreshAsync(false);
        }
    }

    private void Uninstall(PluginMarketRowViewModel? row)
    {
        if (row == null || !row.IsInstalled) return;
        var msg = Lang.TF("market.uninstallConfirmBody", row.DisplayName);
        if (Confirm?.Invoke(msg, Lang.T("market.uninstallConfirmTitle")) != true) return;

        _seam.Uninstall(row.Entry.Id);
        StatusText = Lang.TF("market.uninstallSuccess", row.DisplayName);
        RefreshHostPluginList?.Invoke();
        _ = RefreshAsync(false);
    }
}
