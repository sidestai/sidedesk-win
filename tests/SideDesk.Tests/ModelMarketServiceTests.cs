using System;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Services.Market;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ModelMarketService 测试：四层加载链（未过期缓存 → 远程 → 过期缓存 → 随包兜底）。
/// 传输层/随包加载用 stub 注入，不依赖真实网络与输出目录；每个测试用独立缓存路径避免串扰。
/// </summary>
public class ModelMarketServiceTests
{
    private static string TempCachePath() =>
        Path.Combine(Path.GetTempPath(), $"sd_mm_cache_{Guid.NewGuid():N}.json");

    private const string CatalogJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-10-01T00:00:00Z",
        "models": [
            { "id": "m1", "providerId": "deepseek", "modelId": "deepseek-chat", "name": "DeepSeek V3" }
        ]
    }
    """;

    private const string BundledJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-09-01T00:00:00Z",
        "models": [
            { "id": "bundled", "providerId": "qwen", "modelId": "qwen-plus", "name": "Qwen Plus" }
        ]
    }
    """;

    private static void WriteCache(string path, string json, DateTime? writeTimeUtc = null)
    {
        File.WriteAllText(path, json);
        if (writeTimeUtc != null)
            File.SetLastWriteTimeUtc(path, writeTimeUtc.Value);
    }

    // ── 加载链 ────────────────────────────────────────────────────────

    [Fact]
    public async Task 远程成功_返回远程并写缓存()
    {
        var cache = TempCachePath();
        var svc = new ModelMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(CatalogJson),
            loadBundledJson: () => BundledJson,
            cachePath: cache);

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Models);
        Assert.Equal("m1", cat.Models[0].Id);
        Assert.True(File.Exists(cache));
    }

    [Fact]
    public async Task 未过期缓存_短路不拉远程()
    {
        var cache = TempCachePath();
        WriteCache(cache, CatalogJson);
        var fetchCalls = 0;
        var svc = new ModelMarketService(
            fetchCatalogJson: _ => { fetchCalls++; return Task.FromResult<string?>(null); },
            loadBundledJson: () => BundledJson,
            cachePath: cache);

        var cat = await svc.LoadCatalogAsync();

        Assert.Equal(0, fetchCalls);
        Assert.Single(cat.Models);
        Assert.Equal("m1", cat.Models[0].Id);
    }

    [Fact]
    public async Task 远程失败_回落过期缓存()
    {
        var cache = TempCachePath();
        // 写入远超 TTL 的旧缓存
        WriteCache(cache, CatalogJson, DateTime.UtcNow - TimeSpan.FromHours(2));
        var svc = new ModelMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            loadBundledJson: () => BundledJson,
            cachePath: cache);

        var cat = await svc.LoadCatalogAsync();

        Assert.Single(cat.Models);
        Assert.Equal("m1", cat.Models[0].Id);
    }

    [Fact]
    public async Task 远程失败且无缓存_回落随包清单()
    {
        var svc = new ModelMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            loadBundledJson: () => BundledJson,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Models);
        Assert.Equal("bundled", cat.Models[0].Id);
    }

    [Fact]
    public async Task 全部来源失败_返回空目录()
    {
        var svc = new ModelMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            loadBundledJson: () => null,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Empty(cat.Models);
    }

    [Fact]
    public async Task 远程返回坏JSON_回落随包清单()
    {
        var svc = new ModelMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>("{bad json"),
            loadBundledJson: () => BundledJson,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Models);
        Assert.Equal("bundled", cat.Models[0].Id);
    }
}
