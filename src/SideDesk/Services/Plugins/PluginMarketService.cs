using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SideDesk.Services.Plugins;

/// <summary>安装结果 DTO（独立类型，供 IPluginMarketSeam 消费，不依赖 PluginMarketService）</summary>
public readonly record struct PluginMarketInstallResult(bool Ok, PluginConfig? Config, string ErrorKey, string? ErrorDetail = null);

/// <summary>
/// 插件市场服务：目录拉取（缓存 TTL 30 分钟）、下载校验安装。
/// 传输层可注入 stub 便于单测；生产路径走 <see cref="HttpLog.SendAsync"/>。
/// </summary>
public class PluginMarketService
{

    private const int CacheTtlMinutes = 30;
    private static readonly string DefaultCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");

    private readonly Func<string, Task<string?>>? _fetchCatalogJson;
    private readonly Func<string, string, Task<string>>? _downloadToFile;
    private readonly string _cachePath;
    private readonly string _samplesDir;
    private string _lastBaseUrl = "";

    /// <summary>生产构造：走真实 HTTP</summary>
    public PluginMarketService() : this(null, null) { }

    /// <summary>测试构造：注入 stub 传输层与独立缓存路径（samplesDir 可指向假样例目录）</summary>
    public PluginMarketService(
        Func<string, Task<string?>>? fetchCatalogJson,
        Func<string, string, Task<string>>? downloadToFile,
        string? cachePath = null,
        string? samplesDir = null)
    {
        _fetchCatalogJson = fetchCatalogJson;
        _downloadToFile = downloadToFile;
        _cachePath = cachePath ?? Path.Combine(DefaultCacheDir, "plugin-market-cache.json");
        _samplesDir = samplesDir ?? Path.Combine(AppContext.BaseDirectory, "market-samples");
    }

    // ==================== 目录加载 ====================

    /// <summary>
    /// 加载市场目录。优先走网络（30 分钟内不强制刷新则用缓存）；网络失败回落本地缓存。
    /// 缓存路径：%LocalAppData%\SideDesk\plugin-market-cache.json
    /// </summary>
    public async Task<PluginMarketCatalog> LoadCatalogAsync(bool forceRefresh = false)
    {
        var cat = await LoadCatalogCoreAsync(forceRefresh).ConfigureAwait(false);
        // #436：随包样例并入（remote 优先去重——Merge 既有语义）；断网/空目录时样例仍可见可装
        cat.Plugins = PluginMarketCatalog.Merge(cat.Plugins, LoadSampleEntries());
        return cat;
    }

    private async Task<PluginMarketCatalog> LoadCatalogCoreAsync(bool forceRefresh)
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

    /// <summary>扫描随包样例目录（&lt;exe&gt;/market-samples/&lt;id&gt;/plugin.json）构目录条目（#436）。</summary>
    private List<PluginMarketCatalogEntry> LoadSampleEntries()
    {
        var entries = new List<PluginMarketCatalogEntry>();
        try
        {
            if (!Directory.Exists(_samplesDir)) return entries;
            foreach (var dir in Directory.EnumerateDirectories(_samplesDir))
            {
                var manifest = Path.Combine(dir, "plugin.json");
                if (!File.Exists(manifest)) continue;
                try
                {
                    var json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(manifest));
                    var e = new PluginMarketCatalogEntry
                    {
                        Id = json.Value<string>("id") ?? Path.GetFileName(dir),
                        Name = json.Value<string>("name") ?? "",
                        Version = json.Value<string>("version") ?? "0.0.0",
                        Description = json.Value<string>("description") ?? "",
                        Author = json.Value<string>("author") ?? "",
                        Mode = json.Value<string>("mode") ?? "native",
                        Source = "Sample",
                    };
                    if (json["nameI18n"] is Newtonsoft.Json.Linq.JObject ni) e.NameI18n = ni.ToObject<Dictionary<string, string>>();
                    if (json["descriptionI18n"] is Newtonsoft.Json.Linq.JObject di) e.DescriptionI18n = di.ToObject<Dictionary<string, string>>();
                    if (json["permissions"] is Newtonsoft.Json.Linq.JArray pa) e.Permissions = pa.ToObject<List<string>>() ?? new();
                    if (!string.IsNullOrEmpty(e.Id)) entries.Add(e);
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Warn($"[PluginMarket] sample manifest parse failed ({dir}): {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] sample scan failed: {ex.Message}");
        }
        return entries;
    }

    /// <summary>样例目录直装：压成临时 zip 复用既有安装管线（门禁/落位/通知全同款）。</summary>
    private static async Task<PluginMarketInstallResult> InstallFromSampleDirectoryAsync(string sampleDir)
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"sd_sample_{Guid.NewGuid():N}.zip");
        try
        {
            System.IO.Compression.ZipFile.CreateFromDirectory(sampleDir, tempZip);
            var result = await PluginInstallPipeline.InstallFromZipAsync(tempZip).ConfigureAwait(false);
            return new PluginMarketInstallResult(result.Ok, result.Config, result.ErrorKey, result.ErrorDetail);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] sample install failed: {ex.Message}");
            return new PluginMarketInstallResult(false, null, "market.pluginInstallFailed", ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { } // 静默: 临时 zip 清理失败不影响安装结果
        }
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
    public async Task<PluginMarketInstallResult> InstallAsync(PluginMarketCatalogEntry entry, IProgress<double>? progress = null)
    {
        if (entry == null || string.IsNullOrEmpty(entry.Id))
            return new PluginMarketInstallResult(false, null, "market.pluginManifestMissingId");

        // 随包样例（#436）：market-samples 内有该 id 的目录 → 本地直装（安装包分发渠道自身保障完整性，
        // 不走下载与 sha256；权限确认仍由 ViewModel 层统一弹出）
        var sampleDir = Path.Combine(_samplesDir, entry.Id);
        if (Directory.Exists(sampleDir) && File.Exists(Path.Combine(sampleDir, "plugin.json")))
            return await InstallFromSampleDirectoryAsync(sampleDir).ConfigureAwait(false);

        // sha256 强制：市场条目必须带 hash，缺失直接拒装（不下载）
        if (string.IsNullOrWhiteSpace(entry.Sha256))
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] entry {entry.Id} missing sha256, refuse install");
            return new PluginMarketInstallResult(false, null, "market.integrityCheckFailed");
        }

        var downloadUrl = ResolveDownloadUrl(entry);
        if (string.IsNullOrEmpty(downloadUrl))
            return new PluginMarketInstallResult(false, null, "market.pluginDownloadFailedHttp", "0");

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
                await PluginInstallPipeline.DownloadHttpAsync(downloadUrl, tempZip, progress: progress);
            }

            if (!File.Exists(tempZip))
                return new PluginMarketInstallResult(false, null, "market.pluginDownloadFailedHttp", "0");

            // 2. sha256 完整性校验
            if (!PluginInstallPipeline.VerifySha256(tempZip, entry.Sha256))
                return new PluginMarketInstallResult(false, null, "market.integrityCheckFailed");

            // 3. 委托安装管线（含 minHostVersion/apiVersion 门禁）
            var result = await PluginInstallPipeline.InstallFromZipAsync(tempZip, entry.Sha256);
            return new PluginMarketInstallResult(result.Ok, result.Config, result.ErrorKey, result.ErrorDetail);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarket] install failed: {ex.Message}");
            return new PluginMarketInstallResult(false, null, "market.pluginInstallFailed", ex.Message);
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
}
