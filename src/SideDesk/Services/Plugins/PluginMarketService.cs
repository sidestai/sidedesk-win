using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件市场服务：目录拉取（缓存 TTL 30 分钟）、下载校验安装、已装扫描。
/// 传输层可注入 stub 便于单测；生产路径走 <see cref="HttpLog.SendAsync"/>。
/// </summary>
public class PluginMarketService
{
    /// <summary>安装结果（公开给 ViewModel 消费）</summary>
    public readonly record struct InstallOutcome(bool Ok, PluginConfig? Config, string ErrorKey, string? ErrorDetail = null);

    private const int CacheTtlMinutes = 30;
    private static readonly string DefaultCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");

    private readonly Func<string, Task<string?>>? _fetchCatalogJson;
    private readonly Func<string, string, Task<string>>? _downloadToFile;
    private readonly string _cachePath;
    private string _lastBaseUrl = "";

    /// <summary>生产构造：走真实 HTTP</summary>
    public PluginMarketService() : this(null, null) { }

    /// <summary>测试构造：注入 stub 传输层与独立缓存路径</summary>
    public PluginMarketService(
        Func<string, Task<string?>>? fetchCatalogJson,
        Func<string, string, Task<string>>? downloadToFile,
        string? cachePath = null)
    {
        _fetchCatalogJson = fetchCatalogJson;
        _downloadToFile = downloadToFile;
        _cachePath = cachePath ?? Path.Combine(DefaultCacheDir, "plugin-market-cache.json");
    }

    // ==================== 目录加载 ====================

    /// <summary>
    /// 加载市场目录。优先走网络（30 分钟内不强制刷新则用缓存）；网络失败回落本地缓存。
    /// 缓存路径：%LocalAppData%\SideDesk\plugin-market-cache.json
    /// </summary>
    public async Task<PluginMarketCatalog> LoadCatalogAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && TryLoadCache(out var cached))
        {
            Framework.RuntimeLog.Debug("[PluginMarket] catalog cache hit");
            return cached!;
        }

        var url = Constants.URLs.ServerBaseUrl + "/api/plugin-market/list";
        try
        {
            var json = _fetchCatalogJson != null
                ? await _fetchCatalogJson(url)
                : await FetchCatalogHttpAsync(url);

            if (!string.IsNullOrEmpty(json))
            {
                var cat = PluginMarketCatalog.Parse(json!);
                if (cat.Plugins.Count > 0)
                {
                    _lastBaseUrl = cat.BaseUrl ?? "";
                    SaveCache(json!);
                    return cat;
                }
            }
            Framework.RuntimeLog.Warn("[PluginMarket] catalog empty or parse failed");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] catalog fetch failed: {ex.Message}");
        }

        // 网络失败 → 回落缓存
        if (TryLoadCache(out var fallback))
        {
            Framework.RuntimeLog.Debug("[PluginMarket] catalog fallback to cache");
            return fallback!;
        }
        return new PluginMarketCatalog();
    }

    /// <summary>生产 HTTP 拉取目录 JSON</summary>
    private static async Task<string?> FetchCatalogHttpAsync(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await HttpLog.SendAsync(http, req, logBody: false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync();
    }

    private bool TryLoadCache(out PluginMarketCatalog? catalog)
    {
        catalog = null;
        try
        {
            if (!File.Exists(_cachePath)) return false;
            var info = new FileInfo(_cachePath);
            if (DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromMinutes(CacheTtlMinutes))
                return false;
            var cat = PluginMarketCatalog.Parse(File.ReadAllText(_cachePath));
            if (cat.Plugins.Count == 0) return false;
            catalog = cat;
            return true;
        }
        catch { return false; }
    }

    private void SaveCache(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(_cachePath, json);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] cache write failed: {ex.Message}");
        }
    }

    // ==================== 安装 ====================

    /// <summary>
    /// 下载并安装插件：流式下载 → sha256 校验 → <see cref="PluginInstallPipeline.InstallFromZipAsync"/>。
    /// entry.Url 为空时用 catalog.BaseUrl + entry.File 拼接。
    /// </summary>
    /// <param name="entry">市场条目</param>
    /// <param name="progress">下载进度（0~1），可空</param>
    public async Task<InstallOutcome> InstallAsync(PluginMarketCatalogEntry entry, IProgress<double>? progress = null)
    {
        if (entry == null || string.IsNullOrEmpty(entry.Id))
            return new InstallOutcome(false, null, "market.pluginManifestMissingId");

        // sha256 强制：市场条目必须带 hash，缺失直接拒装（不下载）
        if (string.IsNullOrWhiteSpace(entry.Sha256))
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] entry {entry.Id} missing sha256, refuse install");
            return new InstallOutcome(false, null, "market.integrityCheckFailed");
        }

        var downloadUrl = ResolveDownloadUrl(entry);
        if (string.IsNullOrEmpty(downloadUrl))
            return new InstallOutcome(false, null, "market.pluginDownloadFailedHttp", "0");

        var tempZip = Path.Combine(Path.GetTempPath(), $"sd_market_{Guid.NewGuid():N}.zip");
        try
        {
            // 1. 流式下载到临时文件
            if (_downloadToFile != null)
            {
                await _downloadToFile(downloadUrl, tempZip);
            }
            else
            {
                await DownloadHttpAsync(downloadUrl, tempZip, progress);
            }

            if (!File.Exists(tempZip))
                return new InstallOutcome(false, null, "market.pluginDownloadFailedHttp", "0");

            // 2. sha256 完整性校验
            if (!PluginInstallPipeline.VerifySha256(tempZip, entry.Sha256))
                return new InstallOutcome(false, null, "market.integrityCheckFailed");

            // 3. 委托安装管线（含 minHostVersion/apiVersion 门禁）
            var result = await PluginInstallPipeline.InstallFromZipAsync(tempZip, entry.Sha256);
            return new InstallOutcome(result.Ok, result.Config, result.ErrorKey, result.ErrorDetail);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] install failed: {ex.Message}");
            return new InstallOutcome(false, null, "market.pluginInstallFailed", ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
        }
    }

    /// <summary>解析下载地址：Url 为绝对地址时直接用，否则用 _lastBaseUrl + File 拼接</summary>
    private string ResolveDownloadUrl(PluginMarketCatalogEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.Url)
            && (entry.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || entry.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return entry.Url;

        var file = !string.IsNullOrEmpty(entry.Url) ? entry.Url : entry.File;
        if (string.IsNullOrEmpty(file)) return "";

        if (string.IsNullOrEmpty(_lastBaseUrl)) return file;
        return _lastBaseUrl.TrimEnd('/') + "/" + file.TrimStart('/');
    }

    /// <summary>生产 HTTP 流式下载到文件（带进度回调）</summary>
    private static async Task DownloadHttpAsync(string url, string destPath, IProgress<double>? progress)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await HttpLog.SendAsync(http, req, logBody: false,
            completionOption: HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");

        var total = resp.Content.Headers.ContentLength ?? -1;
        await using var fs = File.Create(destPath);
        await using var stream = await resp.Content.ReadAsStreamAsync();
        var buffer = new byte[81920];
        long readTotal = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            await fs.WriteAsync(buffer.AsMemory(0, read));
            readTotal += read;
            if (total > 0 && progress != null)
                progress.Report((double)readTotal / total);
        }
        progress?.Report(1.0);
    }

    // ==================== 已装扫描 ====================

    /// <summary>扫描本地已安装插件配置（委托 PluginLoaderService）</summary>
    public System.Collections.Generic.List<PluginConfig> ScanInstalled()
    {
        return Composition.AppContainer.Resolve<PluginLoaderService>().ScanAllPluginConfigs();
    }
}
