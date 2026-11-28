using System;
using System.Diagnostics;
using System.Windows.Input;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using Velopack;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-关于页（[UI-2] #72 Stage 4d 第四批）：产品信息、自动更新、支持链接。
/// <para>
/// 整改前这一页散在 <c>SettingsWindow.xaml</c> 的 pageAbout 段加 <c>SettingsWindow.xaml.cs</c>
/// 的「自动更新」region 里：版本号与图标直接读进程文件、更新流程直接抓 <c>VelopackUpdateService</c>
/// 单例、进度与状态事件在窗口里 <c>Dispatcher.Invoke</c> 回写控件，零测试覆盖。
/// 现在更新服务经 <see cref="IUpdateService"/> 注入替身（Velopack 的 <c>UpdateInfo</c> 在本类里
/// 收成不透明 <c>object</c> 句柄，ViewModel 不认识 Velopack 类型），版本号 / 图标 / 设置读写 /
/// 语言判定 / 线程编组全部可注入，可脱离 WPF、Velopack 与真实进程单测。
/// 一次性初始化放在构造器里（对齐旧 <c>InitUpdateUI</c> 在窗口构造时调一次的时机），
/// <see cref="OnPageShown"/> 只刷新随语言变化的部分。
/// </para>
/// </summary>
public sealed class AboutSettingsViewModel : ViewModelBase
{
    // ==================== 更新服务 seam ====================

    /// <summary>自动更新服务（默认实现转发 <see cref="VelopackUpdateService"/>；单测注入替身）</summary>
    public interface IUpdateService
    {
        /// <summary>是否已有下载完、等待重启应用的更新</summary>
        bool IsUpdateReady { get; }

        /// <summary>已就绪的更新句柄（Velopack <c>UpdateInfo</c>，以 object 传递）</summary>
        object? ReadyUpdateInfo { get; }

        Task<object?> CheckForUpdatesAsync();
        Task<bool> DownloadUpdatesAsync(object updateInfo);
        void ApplyAndRestart(object updateInfo);

        event Action<int>? DownloadProgressChanged;
        event Action<string>? UpdateStatusChanged;
        event Action? UpdateReadyChanged;
    }

    /// <summary>seam 的真实实现：把 <see cref="VelopackUpdateService"/> 单例转成不透明句柄。</summary>
    private sealed class VelopackUpdateAdapter : IUpdateService
    {
        private static VelopackUpdateService Real => Composition.AppContainer.Resolve<VelopackUpdateService>();

        public bool IsUpdateReady => Real.IsUpdateReady;

        public object? ReadyUpdateInfo => Real.ReadyUpdateInfo;

        public async Task<object?> CheckForUpdatesAsync() => await Real.CheckForUpdatesAsync();

        public Task<bool> DownloadUpdatesAsync(object updateInfo) => Real.DownloadUpdatesAsync((UpdateInfo)updateInfo);

        public void ApplyAndRestart(object updateInfo) => Real.ApplyAndRestart((UpdateInfo)updateInfo);

        public event Action<int>? DownloadProgressChanged
        {
            add => Real.DownloadProgressChanged += value;
            remove => Real.DownloadProgressChanged -= value;
        }

        public event Action<string>? UpdateStatusChanged
        {
            add => Real.UpdateStatusChanged += value;
            remove => Real.UpdateStatusChanged -= value;
        }

        public event Action? UpdateReadyChanged
        {
            add => Real.UpdateReadyChanged += value;
            remove => Real.UpdateReadyChanged -= value;
        }
    }

    /// <summary>宿主 App（读设置；非 WPF 宿主下为 null，此时自动更新开关读回 false 且不落盘）</summary>
    private static App? Host => System.Windows.Application.Current as App;

    /// <summary>功能建议 &amp; 微屏社区外链（整改前是内联在点击处理里的字面量）</summary>
    private const string CommunityUrl = "https://support.qq.com/products/801966";

    // ==================== 依赖（构造注入，默认真实实现） ====================

    private readonly IUpdateService _update;
    private readonly Func<(string Product, string File)?> _loadVersions;
    private readonly Func<object?> _loadIcon;
    private readonly Func<bool> _loadAutoUpdate;
    private readonly Action<bool> _saveAutoUpdate;
    private readonly Func<bool> _queryShowSupportLinks;
    private readonly Action<Action> _uiInvoke;

    public AboutSettingsViewModel(
        IUpdateService? update = null,
        Func<(string Product, string File)?>? loadVersions = null,
        Func<object?>? loadIcon = null,
        Func<bool>? loadAutoUpdate = null,
        Action<bool>? saveAutoUpdate = null,
        Func<bool>? showSupportLinks = null,
        Action<Action>? uiInvoke = null)
    {
        _update = update ?? new VelopackUpdateAdapter();
        _loadVersions = loadVersions ?? LoadVersionsFromProcess;
        _loadIcon = loadIcon ?? LoadProcessIcon;
        _loadAutoUpdate = loadAutoUpdate ?? (() => Host?.AppSettings.EnableAutoUpdate ?? false);
        _saveAutoUpdate = saveAutoUpdate ?? (v =>
        {
            if (Host is { } app)
            {
                app.AppSettings.EnableAutoUpdate = v;
                app.AppSettings.Save();
            }
        });
        _queryShowSupportLinks = showSupportLinks ?? (() => Lang.Current.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
        _uiInvoke = uiInvoke ?? (action => action());

        CheckUpdateCommand = new AsyncRelayCommand(CheckForUpdatesAsync, () => !_update.IsUpdateReady);
        ApplyUpdateCommand = new RelayCommand(ApplyUpdateAndRestart);
        ContactSupportCommand = new RelayCommand(() => ShowQrDialog?.Invoke());
        OpenCommunityCommand = new RelayCommand(() => OpenUrl?.Invoke(CommunityUrl));

        // 状态行初始值等于旧 XAML 里 {l:T settings.checkUpdateAction} 的静态文案
        _statusText = Lang.T("settings.checkUpdateAction");

        // 一次性初始化：版本号 / 图标 / 开关 / 订阅更新事件（时机与旧 InitUpdateUI 一致）
        Init();
    }

    // ==================== 注入的窗口/宿主能力（由页面 code-behind 接线） ====================

    /// <summary>弹出微信客服二维码对话框</summary>
    public Action? ShowQrDialog { get; set; }

    /// <summary>用系统浏览器打开外链</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>提示框，参数为（标题, 正文）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    // ==================== 状态 ====================

    private string _versionText = "";
    /// <summary>产品版本行（形如「产品版本：1.2.3」）</summary>
    public string VersionText
    {
        get => _versionText;
        private set => SetProperty(ref _versionText, value);
    }

    private string _fileVersionText = "";
    /// <summary>文件版本行（四段构建戳）</summary>
    public string FileVersionText
    {
        get => _fileVersionText;
        private set => SetProperty(ref _fileVersionText, value);
    }

    private object? _iconSource;
    /// <summary>产品图标（从运行中 exe 提取；失败为 null，界面保持隐藏）</summary>
    public object? IconSource
    {
        get => _iconSource;
        private set => SetProperty(ref _iconSource, value);
    }

    private bool _hasIcon;
    /// <summary>拿到了产品图标（XAML 据此显隐 Image，不占位）</summary>
    public bool HasIcon
    {
        get => _hasIcon;
        private set => SetProperty(ref _hasIcon, value);
    }

    private bool _autoUpdateEnabled;
    /// <summary>自动检查并下载更新（切换即刻落盘，等价旧开关的 Click 处理）</summary>
    public bool AutoUpdateEnabled
    {
        get => _autoUpdateEnabled;
        set
        {
            if (SetProperty(ref _autoUpdateEnabled, value)) _saveAutoUpdate(value);
        }
    }

    private string _statusText = "";
    /// <summary>更新状态行（默认「检查更新」，随后被服务事件覆盖）</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private bool _downloadProgressVisible;
    /// <summary>下载进度区可见</summary>
    public bool DownloadProgressVisible
    {
        get => _downloadProgressVisible;
        private set => SetProperty(ref _downloadProgressVisible, value);
    }

    private double _progressValue;
    /// <summary>下载进度百分比（0-100）</summary>
    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    private string _progressText = "0%";
    /// <summary>进度文字（形如「42%」）</summary>
    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    private bool _applyPanelVisible;
    /// <summary>「新版本已就绪，立即重启」区可见</summary>
    public bool ApplyPanelVisible
    {
        get => _applyPanelVisible;
        private set => SetProperty(ref _applyPanelVisible, value);
    }

    private bool _showSupportLinks;
    /// <summary>支持链接可见（仅中文语言，随语言切换重新判定）</summary>
    public bool ShowSupportLinks
    {
        get => _showSupportLinks;
        private set => SetProperty(ref _showSupportLinks, value);
    }

    /// <summary>本次检查到的新版本句柄（服务未就绪时用它兜底重启）</summary>
    private object? _checkedUpdateInfo;

    // ==================== 命令 ====================

    /// <summary>检查更新并自动下载（下载中就绪时不可再点）</summary>
    public AsyncRelayCommand CheckUpdateCommand { get; }

    /// <summary>应用更新并重启</summary>
    public RelayCommand ApplyUpdateCommand { get; }

    /// <summary>联系客服（二维码对话框）</summary>
    public RelayCommand ContactSupportCommand { get; }

    /// <summary>功能建议 &amp; 微屏社区（外链）</summary>
    public RelayCommand OpenCommunityCommand { get; }

    // ==================== 页面生命周期 ====================

    /// <summary>切换到本页时调用：重算语言相关的支持链接显隐（其余状态在构造时初始化好）</summary>
    public void OnPageShown() => ShowSupportLinks = _queryShowSupportLinks();

    // ==================== 更新流程 ====================

    /// <summary>检查更新；有新版本则自动开始下载（进度经事件回写）</summary>
    public async Task CheckForUpdatesAsync()
    {
        ApplyPanelVisible = false;
        DownloadProgressVisible = false;
        try
        {
            var info = await _update.CheckForUpdatesAsync();
            if (info == null) return;

            _checkedUpdateInfo = info;
            DownloadProgressVisible = true;
            ProgressValue = 0;
            ProgressText = "0%";

            bool ok = await _update.DownloadUpdatesAsync(info);
            if (!ok) DownloadProgressVisible = false;
        }
        catch (Exception ex)
        {
            StatusText = Lang.TF("settings.checkFailed", ex.Message);
        }
        finally
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>应用已下载的更新并重启；没有可用更新时提示后返回</summary>
    public void ApplyUpdateAndRestart()
    {
        var info = _update.ReadyUpdateInfo ?? _checkedUpdateInfo;
        if (info == null)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"), Lang.T("settings.noUpdateInformationFound"));
            return;
        }

        try
        {
            _update.ApplyAndRestart(info);
        }
        catch (Exception ex)
        {
            ShowMessage?.Invoke(Lang.T("common.error"), Lang.TF("settings.applyUpdateRestartFailed", ex.Message));
        }
    }

    // ==================== 一次性初始化 ====================

    private void Init()
    {
        var versions = _loadVersions();
        if (versions is { } v)
        {
            VersionText = Lang.TF("settings.productVersionLabel", v.Product);
            FileVersionText = Lang.TF("settings.fileVersionLabel", v.File);
        }

        IconSource = _loadIcon();
        HasIcon = IconSource != null;

        // 直接写字段：初始化不该触发落盘（旧代码设置开关初始值时不保存）
        _autoUpdateEnabled = _loadAutoUpdate();

        _update.DownloadProgressChanged += OnDownloadProgress;
        _update.UpdateStatusChanged += OnUpdateStatus;
        _update.UpdateReadyChanged += OnUpdateReady;

        if (_update.IsUpdateReady)
        {
            ApplyPanelVisible = true;
            StatusText = Lang.T("settings.updateReadyRestart");
        }
    }

    private void OnDownloadProgress(int progress) => _uiInvoke(() =>
    {
        ProgressValue = progress;
        ProgressText = progress + "%";
        if (progress >= 100)
        {
            DownloadProgressVisible = false;
            ApplyPanelVisible = true;
        }
    });

    private void OnUpdateStatus(string status) => _uiInvoke(() => StatusText = status);

    private void OnUpdateReady() => _uiInvoke(() =>
    {
        ApplyPanelVisible = true;
        CommandManager.InvalidateRequerySuggested();
    });

    // ==================== 进程信息默认实现 ====================

    /// <summary>读运行中 exe 的版本：产品版本截掉 SourceLink 的 +commit 后缀，缺失时退回文件版本；失败返回 null（界面留空）</summary>
    private static (string Product, string File)? LoadVersionsFromProcess()
    {
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(Environment.ProcessPath ?? "");
            string fileVersion = fvi.FileVersion ?? "";
            string productVersion = (fvi.ProductVersion ?? "").Split('+')[0];
            if (string.IsNullOrEmpty(productVersion)) productVersion = fileVersion;
            return (productVersion, fileVersion);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从运行中 exe 提取编译期内嵌图标（带缓存）；失败返回 null</summary>
    private static object? LoadProcessIcon()
    {
        try
        {
            return FaviconService.LoadFileIcon(Environment.ProcessPath);
        }
        catch
        {
            return null;
        }
    }
}
