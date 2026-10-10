using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SideDesk.Services.Market;

/// <summary>
/// 模型市场服务：目录四层加载链 —— 未过期缓存(30min) → 远程拉取(成功写缓存) →
/// 过期缓存回落 → 随包 resources/model-market.json 兜底。
/// 与插件市场的差异：回落阶段不检查缓存 TTL（性能数据宁可旧不可无），此处刻意为之。
/// 传输层与随包加载可注入 stub 便于单测；生产路径走 <see cref="HttpLog.SendAsync"/>。
/// </summary>
public class ModelMarketService
{
    private const int CacheTtlMinutes = 30;
    private static readonly string DefaultCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");

    private readonly Func<string, Task<string?>>? _fetchCatalogJson;
    private readonly Func<string?>? _loadBundledJson;
    private readonly string _cachePath;

    /// <summary>生产构造：走真实 HTTP + 随包清单</summary>
    public ModelMarketService() : this(null, null) { }

    /// <summary>测试构造：注入 stub 传输层 / 随包加载 / 独立缓存路径</summary>
    public ModelMarketService(
        Func<string, Task<string?>>? fetchCatalogJson,
        Func<string?>? loadBundledJson = null,
        string? cachePath = null)
    {
        _fetchCatalogJson = fetchCatalogJson;
        _loadBundledJson = loadBundledJson;
        _cachePath = cachePath ?? Path.Combine(DefaultCacheDir, "model-market-cache.json");
    }

    /// <summary>
    /// 加载模型目录。forceRefresh 跳过缓存 TTL 短路；远程失败依次回落过期缓存、随包清单。
    /// </summary>
    public async Task<ModelMarketCatalog> LoadCatalogAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && TryLoadCache(out var cached, checkTtl: true))
        {
            Framework.RuntimeLog.Debug("[ModelMarket] catalog cache hit");
            return cached!;
        }

        var url = Constants.URLs.ServerBaseUrl + "/api/model-market/list";
        try
        {
            var json = _fetchCatalogJson != null
                ? await _fetchCatalogJson(url)
                : await FetchCatalogHttpAsync(url);

            if (!string.IsNullOrEmpty(json))
            {
                var cat = ModelMarketCatalog.Parse(json!);
                if (cat.Models.Count > 0)
                {
                    SaveCache(json!);
                    return cat;
                }
            }
            Framework.RuntimeLog.Warn("[ModelMarket] catalog empty or parse failed");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[ModelMarket] catalog fetch failed: {ex.Message}");
        }

        // 远程失败 → 回落缓存（不限 TTL，刻意与插件市场不同：性能数据宁可旧不可无）
        if (TryLoadCache(out var fallback, checkTtl: false))
        {
            Framework.RuntimeLog.Debug("[ModelMarket] catalog fallback to stale cache");
            return fallback!;
        }

        // 缓存也没有 → 随包清单兜底
        var bundled = (_loadBundledJson ?? LoadBundledDefault)();
        if (!string.IsNullOrEmpty(bundled))
        {
            var cat = ModelMarketCatalog.Parse(bundled!);
            if (cat.Models.Count > 0)
            {
                Framework.RuntimeLog.Debug("[ModelMarket] catalog fallback to bundled json");
                return cat;
            }
        }

        return new ModelMarketCatalog();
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

    /// <summary>生产随包清单加载：输出目录 resources/model-market.json</summary>
    private static string? LoadBundledDefault()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "resources", "model-market.json");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private bool TryLoadCache(out ModelMarketCatalog? catalog, bool checkTtl)
    {
        catalog = null;
        try
        {
            if (!File.Exists(_cachePath)) return false;
            var info = new FileInfo(_cachePath);
            if (checkTtl && DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromMinutes(CacheTtlMinutes))
                return false;
            var cat = ModelMarketCatalog.Parse(File.ReadAllText(_cachePath));
            if (cat.Models.Count == 0) return false;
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
            Framework.RuntimeLog.Warn($"[ModelMarket] cache write failed: {ex.Message}");
        }
    }
}
