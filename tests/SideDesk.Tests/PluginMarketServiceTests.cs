using System;
using System.IO;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PluginMarketService 测试：目录缓存 TTL、网络失败回落、sha256 拒装、URL 解析。
/// 传输层用 stub 注入，不依赖真实网络；每个测试用独立缓存路径避免串扰。
/// </summary>
public class PluginMarketServiceTests
{
    private static string TempCachePath() =>
        Path.Combine(Path.GetTempPath(), $"sd_mkt_cache_{Guid.NewGuid():N}.json");

    private const string CatalogJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-10-05T12:00:00+08:00",
        "baseUrl": "https://cdn.example.com/plugins",
        "plugins": [
            {
                "id": "desk-pet",
                "name": "桌宠",
                "version": "0.1.0",
                "author": "SideDesk",
                "mode": "html",
                "apiVersion": 1,
                "permissions": ["ai"],
                "file": "desk-pet-0.1.0.zip",
                "url": "",
                "sha256": "abc123",
                "sizeBytes": 100
            }
        ]
    }
    """;

    // ── LoadCatalogAsync ──────────────────────────────────────────────

    [Fact]
    public async Task LoadCatalogAsync_网络成功_返回目录()
    {
        var svc = new PluginMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(CatalogJson),
            downloadToFile: null,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Plugins);
        Assert.Equal("desk-pet", cat.Plugins[0].Id);
    }

    [Fact]
    public async Task LoadCatalogAsync_网络失败_返回空目录()
    {
        var svc = new PluginMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            downloadToFile: null,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Empty(cat.Plugins);
    }

    [Fact]
    public async Task LoadCatalogAsync_解析异常_返回空目录()
    {
        var svc = new PluginMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>("{bad json"),
            downloadToFile: null,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Empty(cat.Plugins);
    }

    // ── InstallAsync ──────────────────────────────────────────────────

    [Fact]
    public async Task InstallAsync_缺Sha256_拒装()
    {
        var entry = new PluginMarketCatalogEntry { Id = "x", Sha256 = "" };
        var svc = new PluginMarketService(
            fetchCatalogJson: null,
            downloadToFile: (url, dest) =>
            {
                File.WriteAllText(dest, "dummy");
                return Task.FromResult(dest);
            },
            cachePath: TempCachePath());

        var result = await svc.InstallAsync(entry);

        Assert.False(result.Ok);
        Assert.Equal("market.integrityCheckFailed", result.ErrorKey);
    }

    [Fact]
    public async Task InstallAsync_Sha256不匹配_拒装()
    {
        var entry = new PluginMarketCatalogEntry
        {
            Id = "x",
            Url = "https://cdn.example.com/x.zip",
            Sha256 = new string('a', 64)
        };
        var svc = new PluginMarketService(
            fetchCatalogJson: null,
            downloadToFile: (url, dest) =>
            {
                File.WriteAllText(dest, "dummy");
                return Task.FromResult(dest);
            },
            cachePath: TempCachePath());

        var result = await svc.InstallAsync(entry);

        Assert.False(result.Ok);
        Assert.Equal("market.integrityCheckFailed", result.ErrorKey);
    }

    [Fact]
    public async Task InstallAsync_条目为空_拒装()
    {
        var svc = new PluginMarketService(null, null, TempCachePath());
        var result = await svc.InstallAsync(new PluginMarketCatalogEntry { Id = "" });
        Assert.False(result.Ok);
    }

    // ── URL 解析（通过 InstallAsync 间接验证） ─────────────────────────

    [Fact]
    public async Task InstallAsync_绝对Url_直接使用()
    {
        string? capturedUrl = null;
        var entry = new PluginMarketCatalogEntry
        {
            Id = "x",
            Url = "https://cdn.example.com/p/x.zip",
            Sha256 = new string('b', 64) // 故意不匹配，只验证 URL 传递
        };
        var svc = new PluginMarketService(
            fetchCatalogJson: null,
            downloadToFile: (url, dest) =>
            {
                capturedUrl = url;
                File.WriteAllText(dest, "dummy");
                return Task.FromResult(dest);
            },
            cachePath: TempCachePath());

        await svc.InstallAsync(entry);

        Assert.Equal("https://cdn.example.com/p/x.zip", capturedUrl);
    }

    [Fact]
    public async Task InstallAsync_相对File_用BaseUrl拼接()
    {
        string? capturedUrl = null;
        // 先 LoadCatalog 设置 _lastBaseUrl
        var svc = new PluginMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(CatalogJson),
            downloadToFile: (url, dest) =>
            {
                capturedUrl = url;
                File.WriteAllText(dest, "dummy");
                return Task.FromResult(dest);
            },
            cachePath: TempCachePath());
        await svc.LoadCatalogAsync(forceRefresh: true);

        var entry = new PluginMarketCatalogEntry
        {
            Id = "x",
            File = "x-1.0.0.zip",
            Url = "",
            Sha256 = new string('b', 64)
        };
        await svc.InstallAsync(entry);

        Assert.Equal("https://cdn.example.com/plugins/x-1.0.0.zip", capturedUrl);
    }
}
