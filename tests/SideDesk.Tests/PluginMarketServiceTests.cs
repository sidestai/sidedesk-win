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

    // ── 随包样例（#436）：market-samples 并入生产目录 ─────────────────

    private static string TempSamplesDir(params (string id, string version, string name)[] plugins)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd-samples-" + Guid.NewGuid().ToString("N"));
        foreach (var (id, version, name) in plugins)
        {
            var p = Path.Combine(dir, id);
            Directory.CreateDirectory(p);
            File.WriteAllText(Path.Combine(p, "plugin.json"),
                $$"""{"id":"{{id}}","name":"{{name}}","version":"{{version}}","mode":"html","permissions":["ai"]}""");
        }
        return dir;
    }

    [Fact]
    public async Task 随包样例_断网空目录_样例并入可见()
    {
        var samples = TempSamplesDir(("hello-world", "1.0.0", "你好世界"));
        try
        {
            var svc = new PluginMarketService(
                fetchCatalogJson: _ => Task.FromResult<string?>(null),
                downloadToFile: null,
                cachePath: TempCachePath(),
                samplesDir: samples);

            var cat = await svc.LoadCatalogAsync(forceRefresh: true);

            var sample = Assert.Single(cat.Plugins);
            Assert.Equal("hello-world", sample.Id);
            Assert.Equal("Sample", sample.Source);
            Assert.Contains("ai", sample.Permissions);   // 权限声明带出 → 安装确认弹窗可用（与市场链路一致）
        }
        finally { try { Directory.Delete(samples, true); } catch { } }
    }

    [Fact]
    public async Task 随包样例_远程同id_远程优先去重()
    {
        var samples = TempSamplesDir(("desk-pet", "0.9.0", "旧版本样例"));
        try
        {
            var svc = new PluginMarketService(
                fetchCatalogJson: _ => Task.FromResult<string?>(CatalogJson),   // 含 desk-pet
                downloadToFile: null,
                cachePath: TempCachePath(),
                samplesDir: samples);

            var cat = await svc.LoadCatalogAsync(forceRefresh: true);

            Assert.Single(cat.Plugins);
            Assert.Equal("Remote", cat.Plugins[0].Source);   // Merge 既有语义：remote 优先
        }
        finally { try { Directory.Delete(samples, true); } catch { } }
    }

    [Fact]
    public async Task 随包样例_目录无清单_静默跳过()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd-samples-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "not-a-plugin"));   // 无 plugin.json
        try
        {
            var svc = new PluginMarketService(
                fetchCatalogJson: _ => Task.FromResult<string?>(null),
                downloadToFile: null,
                cachePath: TempCachePath(),
                samplesDir: dir);

            var cat = await svc.LoadCatalogAsync(forceRefresh: true);
            Assert.Empty(cat.Plugins);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
