using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SideDesk.Services.Market;

/// <summary>
/// Agent 工具市场服务：目录四层加载链（与 <see cref="ModelMarketService"/> 同构，缓存文件与端点独立）——
/// 未过期缓存(30min) → 远程拉取(成功写缓存) → 过期缓存回落 → 随包 resources/agent-tool-market.json 兜底。
/// 工具目录时效性弱于模型性能数据，回落阶段同样不限 TTL（宁可旧不可无）。
/// <para>
/// 安装探测与安装执行是两个正交能力：探测只读 PATH（复用 <see cref="EnvScanService.ResolveOnPath"/>，
/// 不动 EnvScanService.ToolTable——环境扫描页行为不变）；安装只处理 install.kind=npm 条目
/// （委托 <see cref="AgentCliInstaller.InstallPackageAsync"/>），manual 条目由 UI 直接引导官网。
/// </para>
/// </summary>
public class AgentToolMarketService
{
    private const int CacheTtlMinutes = 30;
    private static readonly string DefaultCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");

    private readonly Func<string, Task<string?>>? _fetchCatalogJson;
    private readonly Func<string?>? _loadBundledJson;
    private readonly string _cachePath;

    /// <summary>生产构造：走真实 HTTP + 随包清单</summary>
    public AgentToolMarketService() : this(null, null) { }

    /// <summary>测试构造：注入 stub 传输层 / 随包加载 / 独立缓存路径</summary>
    public AgentToolMarketService(
        Func<string, Task<string?>>? fetchCatalogJson,
        Func<string?>? loadBundledJson = null,
        string? cachePath = null)
    {
        _fetchCatalogJson = fetchCatalogJson;
        _loadBundledJson = loadBundledJson;
        _cachePath = cachePath ?? Path.Combine(DefaultCacheDir, "agent-tool-market-cache.json");
    }

    /// <summary>
    /// 加载工具目录。forceRefresh 跳过缓存 TTL 短路；远程失败依次回落过期缓存、随包清单。
    /// </summary>
    public async Task<AgentToolMarketCatalog> LoadCatalogAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && TryLoadCache(out var cached, checkTtl: true))
        {
            Framework.RuntimeLog.Debug("[AgentToolMarket] catalog cache hit");
            return cached!;
        }

        var url = Constants.URLs.ServerBaseUrl + "/api/agent-tool-market/list";
        try
        {
            var json = _fetchCatalogJson != null
                ? await _fetchCatalogJson(url)
                : await FetchCatalogHttpAsync(url);

            if (!string.IsNullOrEmpty(json))
            {
                var cat = AgentToolMarketCatalog.Parse(json!);
                if (cat.Tools.Count > 0)
                {
                    SaveCache(json!);
                    return cat;
                }
            }
            Framework.RuntimeLog.Warn("[AgentToolMarket] catalog empty or parse failed");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[AgentToolMarket] catalog fetch failed: {ex.Message}");
        }

        // 远程失败 → 回落缓存（不限 TTL：工具目录时效性弱，宁可旧不可无）
        if (TryLoadCache(out var fallback, checkTtl: false))
        {
            Framework.RuntimeLog.Debug("[AgentToolMarket] catalog fallback to stale cache");
            return fallback!;
        }

        // 缓存也没有 → 随包清单兜底
        var bundled = (_loadBundledJson ?? LoadBundledDefault)();
        if (!string.IsNullOrEmpty(bundled))
        {
            var cat = AgentToolMarketCatalog.Parse(bundled!);
            if (cat.Tools.Count > 0)
            {
                Framework.RuntimeLog.Debug("[AgentToolMarket] catalog fallback to bundled json");
                return cat;
            }
        }

        return new AgentToolMarketCatalog();
    }

    /// <summary>
    /// 本机安装探测（纯读 PATH）：detectExes 命中任一可执行名即视为已装。
    /// pathDirs 缺省取进程 PATH；dsh 桌面版等不走 PATH 的安装形态探测不到属预期（gateway 侧另有 resolveDirs 兜底）。
    /// </summary>
    public static bool DetectInstalled(AgentToolMarketCatalogEntry entry, IEnumerable<string>? pathDirs = null)
    {
        if (entry.DetectExes.Count == 0) return false;
        var dirs = pathDirs ?? AgentCliInstaller.SplitPath(Environment.GetEnvironmentVariable("PATH"));
        return EnvScanService.ResolveOnPath(dirs, entry.DetectExes.ToArray()) != null;
    }

    /// <summary>
    /// 安装 npm 条目（委托 <see cref="AgentCliInstaller"/>，同超时/日志/失败面）。
    /// 仅处理 install.kind=npm；manual 条目不应走到这里（UI 直接开官网）。
    /// </summary>
    public static Task<AgentCliInstaller.InstallResult> InstallAsync(
        AgentToolMarketCatalogEntry entry,
        AgentCliInstaller.CliRunner? runner = null,
        IEnumerable<string>? pathDirs = null)
        => entry.Install.IsNpm
            ? AgentCliInstaller.InstallPackageAsync(entry.Install.Package, runner, pathDirs)
            : Task.FromResult(new AgentCliInstaller.InstallResult(false, AgentCliInstaller.ExitCodeNoNpm, "", ""));

    /// <summary>生产 HTTP 拉取目录 JSON</summary>
    private static async Task<string?> FetchCatalogHttpAsync(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await HttpLog.SendAsync(http, req, logBody: false);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync();
    }

    /// <summary>生产随包清单加载：输出目录 resources/agent-tool-market.json</summary>
    private static string? LoadBundledDefault()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "resources", "agent-tool-market.json");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private bool TryLoadCache(out AgentToolMarketCatalog? catalog, bool checkTtl)
    {
        catalog = null;
        try
        {
            if (!File.Exists(_cachePath)) return false;
            var info = new FileInfo(_cachePath);
            if (checkTtl && DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromMinutes(CacheTtlMinutes))
                return false;
            var cat = AgentToolMarketCatalog.Parse(File.ReadAllText(_cachePath));
            if (cat.Tools.Count == 0) return false;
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
            Framework.RuntimeLog.Warn($"[AgentToolMarket] cache write failed: {ex.Message}");
        }
    }
}
