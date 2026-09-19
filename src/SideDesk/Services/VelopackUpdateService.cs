using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Velopack;
using Velopack.Sources;

namespace SideDesk.Services;

public sealed class VelopackUpdateService
{
    private static readonly Lazy<VelopackUpdateService> _instance = new(() => new VelopackUpdateService());
    public static VelopackUpdateService Instance => _instance.Value;

    private readonly string _sourceUrl = Constants.URLs.VelopackUpdateUrl;
    private UpdateManager? _updateManager;
    private bool _isDownloading;
    private string _resolvedUpdateUrl = "";

    public event Action<int>? DownloadProgressChanged;
    public event Action<string>? UpdateStatusChanged;
    public UpdateInfo? ReadyUpdateInfo { get; private set; }
    public bool IsUpdateReady { get; private set; }
    public event Action? UpdateReadyChanged;

    private int _silentCheckFailureCount = 0;
    private const int MaxSilentCheckFailures = 3;

    private VelopackUpdateService()
    {
        InitializeManager();
    }

    /// <summary>
    /// 初始化更新管理器：自建更新服务器（SimpleWebSource，存放 vpk pack 产出的 RELEASES / packages）
    /// </summary>
    public void InitializeManager()
    {
        try
        {
            _resolvedUpdateUrl = _sourceUrl;
            var source = new SimpleWebSource(_resolvedUpdateUrl);
            _updateManager = new UpdateManager(source);
            Framework.RuntimeLog.Info($"[VelopackUpdate] update manager initialized, source: {_resolvedUpdateUrl}");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Error($"[VelopackUpdate] failed to init update manager: {ex.Message}");
        }
    }

    /// <summary>
    /// 检测是否有新版本可用
    /// </summary>
    public async Task<UpdateInfo?> CheckForUpdatesAsync()
    {
        if (_updateManager == null)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] update manager not initialized");
            UpdateStatusChanged?.Invoke(Framework.Lang.T("update.updateManagerNotInitialized"));
            return null;
        }

        // 开发模式（调试器挂载/环境变量/构建目录运行）：跳过更新检查，避免调试期间被自动更新重启
        if (Framework.RuntimeMode.IsDev && _updateManager.IsInstalled)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] dev mode (debugger/SIDESK_DEV), update check skipped");
            return null;
        }

        // 未经 Velopack 安装（直接从构建输出目录运行的开发版/便携版）时，
        // CheckForUpdatesAsync 内部 EnsureInstalled() 会抛 NotInstalledException。
        // 提前拦截：跳过网络诊断与检查，给出明确本地化提示，避免异常噪音（此类运行方式本就不支持自更新）。
        if (!_updateManager.IsInstalled)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] application is not installed (portable/dev run); update check unavailable");
            UpdateStatusChanged?.Invoke(Framework.Lang.T("update.notInstalled"));
            return null;
        }

        try
        {
            UpdateStatusChanged?.Invoke(Framework.Lang.T("update.checkingForUpdates"));
            Framework.RuntimeLog.Info("[VelopackUpdate] checking for updates...");

            // 预诊断网络连通性
            var networkOk = await DiagnoseNetworkAsync();
            if (!networkOk)
            {
                UpdateStatusChanged?.Invoke(Framework.Lang.T("update.networkUnavailable"));
                Framework.RuntimeLog.Warn("[VelopackUpdate] network diagnostics failed, skipping update check");
                return null;
            }

            var updateInfo = await _updateManager.CheckForUpdatesAsync();

            if (updateInfo != null)
            {
                UpdateStatusChanged?.Invoke(Framework.Lang.TF("update.newVersionFound", updateInfo.TargetFullRelease.Version));
                Framework.RuntimeLog.Info($"[VelopackUpdate] new version found: {updateInfo.TargetFullRelease.Version}");
            }
            else
            {
                UpdateStatusChanged?.Invoke(Framework.Lang.T("update.alreadyLatest"));
                Framework.RuntimeLog.Info("[VelopackUpdate] already on the latest version");
            }

            return updateInfo;
        }
        catch (Exception ex)
        {
            var friendlyMsg = BuildFriendlyErrorMessage(ex);
            UpdateStatusChanged?.Invoke(friendlyMsg);
            Framework.RuntimeLog.Error($"[VelopackUpdate] update check failed: {ex}");
            return null;
        }
    }

    /// <summary>
    /// 后台下载增量更新包，带进度回调
    /// </summary>
    public async Task<bool> DownloadUpdatesAsync(UpdateInfo updateInfo)
    {
        if (_updateManager == null || _isDownloading)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] update manager not initialized or download in progress");
            return false;
        }

        try
        {
            _isDownloading = true;
            UpdateStatusChanged?.Invoke(Framework.Lang.T("settings.downloadingUpdate"));
            Framework.RuntimeLog.Info($"[VelopackUpdate] downloading update: {updateInfo.TargetFullRelease.Version}");

            await _updateManager.DownloadUpdatesAsync(updateInfo, progress =>
            {
                DownloadProgressChanged?.Invoke(progress);
                if (progress % 20 == 0)
                {
                    Framework.RuntimeLog.Debug($"[VelopackUpdate] download progress: {progress}%");
                }
            });

            ReadyUpdateInfo = updateInfo;
            IsUpdateReady = true;
            UpdateReadyChanged?.Invoke();
            UpdateStatusChanged?.Invoke(Framework.Lang.TF("update.updateReady", updateInfo.TargetFullRelease.Version));
            Framework.RuntimeLog.Info($"[VelopackUpdate] download complete, update ready");
            return true;
        }
        catch (Exception ex)
        {
            var friendlyMsg = BuildFriendlyErrorMessage(ex);
            UpdateStatusChanged?.Invoke(Framework.Lang.TF("update.failedToDownloadUpdate", friendlyMsg));
            Framework.RuntimeLog.Error($"[VelopackUpdate] update download failed: {ex}");
            return false;
        }
        finally
        {
            _isDownloading = false;
        }
    }

    /// <summary>
    /// 应用更新并重启应用程序
    /// </summary>
    public void ApplyAndRestart(UpdateInfo updateInfo)
    {
        if (_updateManager == null)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] update manager not initialized, cannot apply update");
            return;
        }

        try
        {
            UpdateStatusChanged?.Invoke(Framework.Lang.T("update.applyingUpdateRestartingSoon"));
            Framework.RuntimeLog.Info("[VelopackUpdate] applying update and restarting...");
            _updateManager.ApplyUpdatesAndRestart(updateInfo);
        }
        catch (Exception ex)
        {
            UpdateStatusChanged?.Invoke(Framework.Lang.TF("update.applyFailed", ex.Message));
            Framework.RuntimeLog.Error($"[VelopackUpdate] failed to apply update: {ex}");
        }
    }

    /// <summary>
    /// 启动后静默检测+下载（带失败重试3次，最大失败3次保护）
    /// </summary>
    public async Task StartSilentUpdateCheckAndDownloadAsync()
    {
        // 检查是否启用自动更新
        bool enableAutoUpdate = false;
        try
        {
            enableAutoUpdate = App.Current.Dispatcher.Invoke(() => ((App)App.Current).AppSettings.EnableAutoUpdate);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Error($"[VelopackUpdate] failed to get auto-update settings: {ex.Message}");
            return;
        }

        if (!enableAutoUpdate)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] auto-update disabled, skipping silent check");
            return;
        }

        // 超过最大静默检查失败次数，不再尝试
        if (_silentCheckFailureCount >= MaxSilentCheckFailures)
        {
            Framework.RuntimeLog.Warn($"[VelopackUpdate] silent check failure limit reached ({MaxSilentCheckFailures}), stopping auto checks");
            return;
        }

        Framework.RuntimeLog.Info("[VelopackUpdate] starting silent update check...");

        try
        {
            var updateInfo = await CheckForUpdatesAsync();
            if (updateInfo == null)
            {
                return;
            }

            // 带重试的下载（最多重试3次，间隔5秒）
            const int maxRetries = 3;
            const int retryDelayMs = 5000;

            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    Framework.RuntimeLog.Info($"[VelopackUpdate] silent download attempt {attempt}/{maxRetries}");
                    await DownloadUpdatesAsync(updateInfo);

                    if (IsUpdateReady)
                    {
                        Framework.RuntimeLog.Info("[VelopackUpdate] silent update download succeeded");
                        _silentCheckFailureCount = 0; // 成功后重置失败计数
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Warn($"[VelopackUpdate] silent download attempt {attempt} failed: {ex.Message}");
                }

                if (attempt < maxRetries)
                {
                    Framework.RuntimeLog.Warn($"[VelopackUpdate] retrying in {retryDelayMs}ms...");
                    await Task.Delay(retryDelayMs);
                }
            }

            // 所有重试都失败
            _silentCheckFailureCount++;
            Framework.RuntimeLog.Warn($"[VelopackUpdate] silent update failed, total failures: {_silentCheckFailureCount}/{MaxSilentCheckFailures}");
        }
        catch (Exception ex)
        {
            _silentCheckFailureCount++;
            Framework.RuntimeLog.Warn($"[VelopackUpdate] silent update check error: {ex.Message}, total failures: {_silentCheckFailureCount}/{MaxSilentCheckFailures}");
        }
    }

    /// <summary>
    /// 网络连通性诊断：尝试 HTTP GET 访问更新源的 RELEASES 清单文件
    /// </summary>
    public async Task<bool> DiagnoseNetworkAsync()
    {
        try
        {
            using var httpClient = new HttpClient();
            httpClient.Timeout = TimeSpan.FromSeconds(10);

            var testUrl = $"{_resolvedUpdateUrl}/RELEASES";
            Framework.RuntimeLog.Info($"[VelopackUpdate] network diagnostics: GET {testUrl}");

            var response = await httpClient.GetAsync(testUrl, HttpCompletionOption.ResponseHeadersRead);
            var isSuccess = response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.Found;

            Framework.RuntimeLog.Info($"[VelopackUpdate] network diagnostics result: {response.StatusCode} (reachable={isSuccess})");
            return isSuccess;
        }
        catch (TaskCanceledException)
        {
            Framework.RuntimeLog.Warn("[VelopackUpdate] network diagnostics timed out");
            return false;
        }
        catch (HttpRequestException ex)
        {
            Framework.RuntimeLog.Warn($"[VelopackUpdate] network diagnostics request failed: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[VelopackUpdate] network diagnostics error: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 将异常翻译为用户友好的中文提示
    /// </summary>
    public static string BuildFriendlyErrorMessage(Exception ex)
    {
        if (ex == null)
            return Framework.Lang.T("cloudDrive.unknownError");

        var message = ex.Message ?? "";
        var innerMessage = ex.InnerException?.Message ?? "";

        // 网络相关错误
        if (ex is HttpRequestException || message.Contains("network", StringComparison.OrdinalIgnoreCase))
        {
            if (message.Contains("SSL") || message.Contains("TLS") || innerMessage.Contains("SSL"))
                return Framework.Lang.T("update.sslError");

            if (message.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("timed out", StringComparison.OrdinalIgnoreCase))
                return Framework.Lang.T("update.networkTimeout");

            if (message.Contains("No such host", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("NameResolutionFailure", StringComparison.OrdinalIgnoreCase))
                return Framework.Lang.T("update.dnsFailed");

            return Framework.Lang.TF("update.networkErrorDetail", message);
        }

        // 超时
        if (ex is TaskCanceledException || ex is OperationCanceledException)
            return Framework.Lang.T("update.operationTimedOut");

        // IO 错误
        if (ex is System.IO.IOException)
            return Framework.Lang.TF("update.fileReadWriteError", message);

        // 权限错误
        if (ex is UnauthorizedAccessException)
            return Framework.Lang.T("update.runAsAdminRequired");

        // 通用错误
        return Framework.Lang.TF("update.checkError", message);
    }
}
