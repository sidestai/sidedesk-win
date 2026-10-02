using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-程序管理页（[UI-2] #72 Stage 4d 第五批）：系统安装应用图标墙 + 已注册程序 + 浏览器配置。
/// <para>
/// 整改前这一页的三段实现散在 <c>SettingsWindow.xaml.cs</c>（「系统安装应用」180 行、「程序管理」81 行、
/// 「浏览器管理」179 行）：图标墙按 <c>ActualWidth</c> 算列数并在代码里建瓦片、注册表直接抓
/// <c>_app.ProgramRegistry</c>、浏览器卡片整块命令式拼装、列表行按钮挂 Click、还有一处
/// <c>new Window</c> 的「更多已安装应用」模态窗，零测试覆盖。
/// </para>
/// <para>
/// 现在：注册表经 <see cref="IProgramRegistrySeam"/>、已安装应用枚举经 <see cref="IInstalledAppsSeam"/> 注入替身；
/// 图标加载、文件 / 目录选择器、线程编组全部可注入。列数数学留在本类（由 view 把实测宽度传进来），
/// 便于单测；「更多」由模态窗改为页内浮层（<see cref="IsAllAppsOpen"/>），不再实例化任何对话框，
/// 也就不再撞「UI 层不得新增对话框实例」的门禁计数。
/// </para>
/// </summary>
public sealed class ProgramManagerSettingsViewModel : ViewModelBase
{
    /// <summary>图标瓦片边长 + 间距（整改前的 InstalledAppCell 常量）</summary>
    private const double InstalledAppCell = 46;

    /// <summary>拿不到实际宽度时的兜底（整改前写死 436）</summary>
    private const double FallbackWidth = 436;

    // ==================== 域 seam ====================

    /// <summary>程序注册表（默认实现转发 <c>App.ProgramRegistry</c>；单测注入替身）</summary>
    public interface IProgramRegistrySeam
    {
        IReadOnlyList<ProgramEntry> Programs { get; }
        IReadOnlyList<BrowserConfig> Browsers { get; }
        string DefaultProfileBaseDir { get; }

        void SetDefaultProfileBaseDir(string directory);
        ProgramEntry? AddProgram(string exePath);
        void RemoveProgram(string id);
        BrowserConfig? AddBrowser(string exePath);
        void RemoveBrowser(string id);
        UserDataProfile? AddProfile(string browserId, string directory);
        void RemoveProfile(string browserId, string profileId);
    }

    /// <summary>系统已安装应用枚举（默认实现转发 <see cref="InstalledAppsService"/>；单测注入替身）</summary>
    public interface IInstalledAppsSeam
    {
        IReadOnlyList<InstalledAppsService.InstalledApp> GetCached();
        void EnsureLoaded(Action<IReadOnlyList<InstalledAppsService.InstalledApp>> onScanned);
    }

    /// <summary>宿主 App（拿程序注册表；非 WPF 宿主下为 null，此时各列表为空且写操作不落盘）</summary>
    private static App? Host => System.Windows.Application.Current as App;

    private sealed class ProgramRegistrySeam : IProgramRegistrySeam
    {
        private static ProgramRegistryManager? Registry => Host?.ProgramRegistry;

        public IReadOnlyList<ProgramEntry> Programs => Registry?.Programs ?? (IReadOnlyList<ProgramEntry>)Array.Empty<ProgramEntry>();

        public IReadOnlyList<BrowserConfig> Browsers => Registry?.Browsers ?? (IReadOnlyList<BrowserConfig>)Array.Empty<BrowserConfig>();

        public string DefaultProfileBaseDir => Registry?.DefaultProfileBaseDir ?? "";

        public void SetDefaultProfileBaseDir(string directory)
        {
            if (Registry is not { } registry) return;
            registry.DefaultProfileBaseDir = directory;
            registry.Save();
        }

        public ProgramEntry? AddProgram(string exePath)
        {
            if (Registry is not { } registry) return null;
            var entry = new ProgramEntry { Name = System.IO.Path.GetFileNameWithoutExtension(exePath), ExePath = exePath };
            registry.Programs.Add(entry);
            registry.Save();
            return entry;
        }

        public void RemoveProgram(string id)
        {
            if (Registry is not { } registry) return;
            registry.Programs.RemoveAll(p => p.Id == id);
            registry.Save();
        }

        public BrowserConfig? AddBrowser(string exePath)
        {
            if (Registry is not { } registry) return null;
            var browser = new BrowserConfig { Name = System.IO.Path.GetFileNameWithoutExtension(exePath), ExePath = exePath };
            registry.Browsers.Add(browser);
            registry.Save();
            return browser;
        }

        public void RemoveBrowser(string id)
        {
            if (Registry is not { } registry) return;
            registry.Browsers.RemoveAll(b => b.Id == id);
            registry.Save();
        }

        public UserDataProfile? AddProfile(string browserId, string directory)
        {
            if (Registry?.GetBrowserById(browserId) is not { } browser) return null;
            string name = System.IO.Path.GetFileName(directory);
            if (string.IsNullOrEmpty(name)) name = "Profile";
            var profile = new UserDataProfile { Name = name, Directory = directory };
            browser.Profiles.Add(profile);
            Registry.Save();
            return profile;
        }

        public void RemoveProfile(string browserId, string profileId)
        {
            if (Registry?.GetBrowserById(browserId) is not { } browser) return;
            browser.Profiles.RemoveAll(p => p.Id == profileId);
            Registry.Save();
        }
    }

    private sealed class InstalledAppsSeam : IInstalledAppsSeam
    {
        public IReadOnlyList<InstalledAppsService.InstalledApp> GetCached() => InstalledAppsService.GetCached();

        public void EnsureLoaded(Action<IReadOnlyList<InstalledAppsService.InstalledApp>> onScanned)
            => InstalledAppsService.EnsureLoaded(apps => onScanned(apps));
    }

    // ==================== 依赖（构造注入，默认真实实现） ====================

    private readonly IProgramRegistrySeam _registry;
    private readonly IInstalledAppsSeam _installedApps;
    private readonly Func<string?, Task<object?>> _loadIconAsync;
    private readonly Action<Action> _uiInvoke;

    public ProgramManagerSettingsViewModel(
        IProgramRegistrySeam? registry = null,
        IInstalledAppsSeam? installedApps = null,
        Func<string?, Task<object?>>? loadIconAsync = null,
        Action<Action>? uiInvoke = null)
    {
        _registry = registry ?? new ProgramRegistrySeam();
        _installedApps = installedApps ?? new InstalledAppsSeam();
        _loadIconAsync = loadIconAsync ?? (path => LoadProcessIconThrottledAsync(path));
        _uiInvoke = uiInvoke ?? (action => action());

        AddProgramCommand = new RelayCommand(AddProgram);
        RemoveProgramCommand = new RelayCommand(p =>
        {
            if (p is ProgramRowViewModel row) RemoveProgram(row.Id);
        });
        AddBrowserCommand = new RelayCommand(AddBrowser);
        RemoveBrowserCommand = new RelayCommand(p =>
        {
            if (p is BrowserRowViewModel row) RemoveBrowser(row.Id);
        });
        AddProfileCommand = new RelayCommand(p =>
        {
            if (p is BrowserRowViewModel row) AddProfile(row.Id);
        });
        RemoveProfileCommand = new RelayCommand(p =>
        {
            if (p is ProfileRowViewModel row) RemoveProfile(row.BrowserId, row.Id);
        });
        SelectProfileBaseDirCommand = new RelayCommand(SetProfileBaseDir);
        ShowAllAppsCommand = new RelayCommand(OpenAllApps);

        // 三段初始化与整改前一致：构造时装载（旧代码在窗口构造里调 RefreshProgramList/BrowserList/目录文案）
        ReloadPrograms();
        ReloadBrowsers();
        ReloadProfileBaseDir();
    }

    // ==================== 注入的窗口能力（由页面 code-behind 接线） ====================

    /// <summary>选可执行文件（已注册程序）</summary>
    public Func<string?>? PickProgramExe { get; set; }

    /// <summary>选浏览器可执行文件</summary>
    public Func<string?>? PickBrowserExe { get; set; }

    /// <summary>选默认 Profile 基础目录</summary>
    public Func<string?>? PickProfileBaseDir { get; set; }

    /// <summary>选浏览器 UserData 目录</summary>
    public Func<string?>? PickUserDataDir { get; set; }

    // ==================== 系统安装应用 ====================

    /// <summary>图标墙上显示的瓦片（最多两行，放不下时另出「更多」瓦片）</summary>
    public ObservableCollection<InstalledAppTileViewModel> InstalledAppTiles { get; } = new();

    private bool _showMoreTile;
    /// <summary>显示「更多」瓦片</summary>
    public bool ShowMoreTile
    {
        get => _showMoreTile;
        private set => SetProperty(ref _showMoreTile, value);
    }

    private bool _hasNoInstalledApps;
    /// <summary>还在扫描（或确实没扫到应用）时显示提示文字</summary>
    public bool HasNoInstalledApps
    {
        get => _hasNoInstalledApps;
        private set => SetProperty(ref _hasNoInstalledApps, value);
    }

    private bool _isAllAppsOpen;
    /// <summary>「更多」浮层是否展开（点浮层外的任意处会自动收起）</summary>
    public bool IsAllAppsOpen
    {
        get => _isAllAppsOpen;
        set => SetProperty(ref _isAllAppsOpen, value);
    }

    /// <summary>浮层里的完整应用列表（打开浮层时才填充）</summary>
    public ObservableCollection<InstalledAppRowViewModel> AllAppRows { get; } = new();

    private double _availableWidth;

    // ==================== 已注册程序 ====================

    /// <summary>已注册程序列表</summary>
    public ObservableCollection<ProgramRowViewModel> Programs { get; } = new();

    private bool _hasNoPrograms;
    /// <summary>没有任何已注册程序（XAML 据此显示空态）</summary>
    public bool HasNoPrograms
    {
        get => _hasNoPrograms;
        private set => SetProperty(ref _hasNoPrograms, value);
    }

    // ==================== 浏览器配置 ====================

    /// <summary>浏览器卡片（含各自的 UserData 列表）</summary>
    public ObservableCollection<BrowserRowViewModel> Browsers { get; } = new();

    private string _profileBaseDirText = "";
    /// <summary>默认 Profile 基础目录（未设置时显示「未设置」）</summary>
    public string ProfileBaseDirText
    {
        get => _profileBaseDirText;
        private set => SetProperty(ref _profileBaseDirText, value);
    }

    // ==================== 命令 ====================

    public RelayCommand AddProgramCommand { get; }
    public RelayCommand RemoveProgramCommand { get; }
    public RelayCommand AddBrowserCommand { get; }
    public RelayCommand RemoveBrowserCommand { get; }
    public RelayCommand AddProfileCommand { get; }
    public RelayCommand RemoveProfileCommand { get; }
    public RelayCommand SelectProfileBaseDirCommand { get; }
    public RelayCommand ShowAllAppsCommand { get; }

    // ==================== 页面生命周期 ====================

    /// <summary>切换到本页时调用：先渲染缓存，再触发一次后台扫描（与整改前的 RefreshInstalledApps 同款）</summary>
    public void OnPageShown()
    {
        RenderInstalledApps(_availableWidth, _installedApps.GetCached());
        _installedApps.EnsureLoaded(apps => _uiInvoke(() => RenderInstalledApps(_availableWidth, apps)));
    }

    /// <summary>由 view 在尺寸变化时把实测宽度传进来（布局量不进 ViewModel）</summary>
    public void RenderForWidth(double width)
    {
        _availableWidth = width;
        RenderInstalledApps(width, _installedApps.GetCached());
    }

    /// <summary>按可用宽度重排图标墙：一行 cols 格、最多两行，放不下时末尾换成「更多」</summary>
    public void RenderInstalledApps(double availableWidth, IReadOnlyList<InstalledAppsService.InstalledApp> apps)
    {
        double width = availableWidth > 0 ? availableWidth : FallbackWidth;
        int cols = Math.Max(1, (int)(width / InstalledAppCell));
        if (cols == _lastCols && apps.Count == _lastCount && InstalledAppTiles.Count > 0) return;
        _lastCols = cols;
        _lastCount = apps.Count;

        InstalledAppTiles.Clear();
        HasNoInstalledApps = apps.Count == 0;
        if (apps.Count == 0)
        {
            ShowMoreTile = false;
            return;
        }

        int capacity = cols * 2;
        bool needMore = apps.Count > capacity - 1;
        ShowMoreTile = needMore;
        int show = needMore ? capacity - 1 : Math.Min(apps.Count, capacity);
        foreach (var app in apps.Take(show))
            InstalledAppTiles.Add(new InstalledAppTileViewModel(app.Name, app.IconPath));
        _ = LoadIconsAsync(InstalledAppTiles);
    }

    /// <summary>展开「更多」浮层：填充完整列表并异步补图标</summary>
    public void OpenAllApps()
    {
        var apps = _installedApps.GetCached();
        AllAppRows.Clear();
        foreach (var app in apps)
            AllAppRows.Add(new InstalledAppRowViewModel(app.Name, JoinVersionAndPublisher(app.Version, app.Publisher), app.IconPath));
        IsAllAppsOpen = true;
        _ = LoadIconsAsync(AllAppRows);
    }

    /// <summary>版本与发行者拼一行（都为空则留空，界面不显示副标题）</summary>
    private static string JoinVersionAndPublisher(string? version, string? publisher)
        => string.Join("  ", new[] { version, publisher }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private async Task LoadIconsAsync(IReadOnlyList<IIconTile> tiles)
    {
        foreach (var tile in tiles)
        {
            var icon = await _loadIconAsync(tile.IconPath);
            if (icon != null) _uiInvoke(() => tile.SetIcon(icon));
        }
    }

    // ==================== 已注册程序 / 浏览器配置 ====================

    /// <summary>重读已注册程序</summary>
    public void ReloadPrograms()
    {
        Programs.Clear();
        foreach (var prog in _registry.Programs)
            Programs.Add(new ProgramRowViewModel(prog.Id, prog.Name, prog.ExePath));
        HasNoPrograms = Programs.Count == 0;
    }

    private void AddProgram()
    {
        if (PickProgramExe?.Invoke() is not { Length: > 0 } path) return;
        _registry.AddProgram(path);
        ReloadPrograms();
    }

    private void RemoveProgram(string id)
    {
        _registry.RemoveProgram(id);
        ReloadPrograms();
    }

    /// <summary>重读浏览器配置（含各自 UserData）</summary>
    public void ReloadBrowsers()
    {
        Browsers.Clear();
        foreach (var browser in _registry.Browsers)
        {
            var row = new BrowserRowViewModel(browser.Id, browser.Name, browser.ExePath);
            foreach (var profile in browser.Profiles)
                row.Profiles.Add(new ProfileRowViewModel(browser.Id, profile.Id, profile.Name, profile.Directory));
            Browsers.Add(row);
        }
    }

    private void AddBrowser()
    {
        if (PickBrowserExe?.Invoke() is not { Length: > 0 } path) return;
        _registry.AddBrowser(path);
        ReloadBrowsers();
    }

    private void RemoveBrowser(string id)
    {
        _registry.RemoveBrowser(id);
        ReloadBrowsers();
    }

    private void AddProfile(string browserId)
    {
        if (PickUserDataDir?.Invoke() is not { Length: > 0 } directory) return;
        _registry.AddProfile(browserId, directory);
        ReloadBrowsers();
    }

    private void RemoveProfile(string browserId, string profileId)
    {
        _registry.RemoveProfile(browserId, profileId);
        ReloadBrowsers();
    }

    /// <summary>重读默认 Profile 基础目录文案</summary>
    public void ReloadProfileBaseDir()
        => ProfileBaseDirText = _registry.DefaultProfileBaseDir is { Length: > 0 } dir ? dir : Lang.T("common.notSet");

    private void SetProfileBaseDir()
    {
        if (PickProfileBaseDir?.Invoke() is not { Length: > 0 } directory) return;
        _registry.SetDefaultProfileBaseDir(directory);
        ProfileBaseDirText = directory;
    }

    // ==================== 内部状态 ====================

    private int _lastCols = -1;
    private int _lastCount = -1;

    /// <summary>从运行中 exe / 应用图标文件提图标（节流版）；失败返回 null</summary>
    private static async Task<object?> LoadProcessIconThrottledAsync(string? path)
    {
        try
        {
            return await FaviconService.LoadFileIconThrottledAsync(path);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>带图标的瓦片 / 列表行共用的最小契约（图标异步到达后就地补上）</summary>
public interface IIconTile
{
    string IconPath { get; }
    void SetIcon(object? icon);
}

/// <summary>图标墙上的一格：图标异步到达前显示占位矢量</summary>
public sealed class InstalledAppTileViewModel : ViewModelBase, IIconTile
{
    public InstalledAppTileViewModel(string name, string iconPath)
    {
        Name = name;
        IconPath = iconPath;
    }

    /// <summary>应用名（悬停提示用）</summary>
    public string Name { get; }

    public string IconPath { get; }

    private object? _icon;
    /// <summary>应用图标（读不到则为 null，界面显示占位矢量）</summary>
    public object? Icon
    {
        get => _icon;
        private set => SetProperty(ref _icon, value);
    }

    public void SetIcon(object? icon) => Icon = icon;
}

/// <summary>「更多」浮层里的一行：图标 + 名称 + 版本/发行者</summary>
public sealed class InstalledAppRowViewModel : ViewModelBase, IIconTile
{
    public InstalledAppRowViewModel(string name, string sub, string iconPath)
    {
        Name = name;
        Sub = sub;
        IconPath = iconPath;
    }

    public string Name { get; }

    /// <summary>版本与发行者（形如「1.2.3  Microsoft」；为空则不显示副标题）</summary>
    public string Sub { get; }

    public string IconPath { get; }

    private object? _icon;
    public object? Icon
    {
        get => _icon;
        private set => SetProperty(ref _icon, value);
    }

    public void SetIcon(object? icon) => Icon = icon;
}

/// <summary>已注册程序的一行：名称 + 可执行文件路径 + 删除</summary>
public sealed class ProgramRowViewModel
{
    public ProgramRowViewModel(string id, string name, string exePath)
    {
        Id = id;
        Name = name;
        ExePath = exePath;
    }

    public string Id { get; }
    public string Name { get; }
    public string ExePath { get; }
}

/// <summary>一张浏览器卡片：名称 + 路径 + 若干 UserData</summary>
public sealed class BrowserRowViewModel
{
    public BrowserRowViewModel(string id, string name, string exePath)
    {
        Id = id;
        Name = name;
        ExePath = exePath;
    }

    public string Id { get; }
    public string Name { get; }
    public string ExePath { get; }

    /// <summary>该浏览器的 UserData 列表</summary>
    public ObservableCollection<ProfileRowViewModel> Profiles { get; } = new();
}

/// <summary>一行 UserData：名称 + 目录 + 删除（带浏览器 id 以便回写）</summary>
public sealed class ProfileRowViewModel
{
    public ProfileRowViewModel(string browserId, string id, string name, string directory)
    {
        BrowserId = browserId;
        Id = id;
        Name = name;
        Directory = directory;
    }

    public string BrowserId { get; }
    public string Id { get; }
    public string Name { get; }
    public string Directory { get; }
}
