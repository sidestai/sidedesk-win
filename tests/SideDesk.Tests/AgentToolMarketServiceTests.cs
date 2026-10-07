using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Services;
using SideDesk.Services.Market;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AgentToolMarketService 测试：四层加载链（同模型市场口径）+ 探测/安装两个正交静态能力。
/// 传输层/随包加载用 stub 注入，不依赖真实网络与 PATH。
/// </summary>
public class AgentToolMarketServiceTests
{
    private static string TempCachePath() =>
        Path.Combine(Path.GetTempPath(), $"sd_atm_cache_{Guid.NewGuid():N}.json");

    private const string CatalogJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-10-07T00:00:00Z",
        "tools": [
            { "id": "t1", "name": "Tool One", "install": { "kind": "npm", "package": "@scope/pkg-a" } }
        ]
    }
    """;

    private const string BundledJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-09-01T00:00:00Z",
        "tools": [
            { "id": "bundled", "name": "Bundled Tool" }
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
        var svc = new AgentToolMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(CatalogJson),
            loadBundledJson: () => BundledJson,
            cachePath: cache);

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Tools);
        Assert.Equal("t1", cat.Tools[0].Id);
        Assert.True(File.Exists(cache));
    }

    [Fact]
    public async Task 未过期缓存_短路不拉远程()
    {
        var cache = TempCachePath();
        WriteCache(cache, CatalogJson);
        var fetchCalls = 0;
        var svc = new AgentToolMarketService(
            fetchCatalogJson: _ => { fetchCalls++; return Task.FromResult<string?>(null); },
            loadBundledJson: () => BundledJson,
            cachePath: cache);

        var cat = await svc.LoadCatalogAsync();

        Assert.Equal(0, fetchCalls);
        Assert.Single(cat.Tools);
        Assert.Equal("t1", cat.Tools[0].Id);
    }

    [Fact]
    public async Task 远程失败_回落过期缓存()
    {
        var cache = TempCachePath();
        WriteCache(cache, CatalogJson, DateTime.UtcNow - TimeSpan.FromHours(2));
        var svc = new AgentToolMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            loadBundledJson: () => BundledJson,
            cachePath: cache);

        var cat = await svc.LoadCatalogAsync();

        Assert.Single(cat.Tools);
        Assert.Equal("t1", cat.Tools[0].Id);
    }

    [Fact]
    public async Task 远程失败且无缓存_回落随包清单()
    {
        var svc = new AgentToolMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            loadBundledJson: () => BundledJson,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Tools);
        Assert.Equal("bundled", cat.Tools[0].Id);
    }

    [Fact]
    public async Task 全部来源失败_返回空目录()
    {
        var svc = new AgentToolMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>(null),
            loadBundledJson: () => null,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Empty(cat.Tools);
    }

    [Fact]
    public async Task 远程返回坏JSON_回落随包清单()
    {
        var svc = new AgentToolMarketService(
            fetchCatalogJson: _ => Task.FromResult<string?>("{bad json"),
            loadBundledJson: () => BundledJson,
            cachePath: TempCachePath());

        var cat = await svc.LoadCatalogAsync(forceRefresh: true);

        Assert.Single(cat.Tools);
        Assert.Equal("bundled", cat.Tools[0].Id);
    }

    // ── DetectInstalled（PATH 探测） ──────────────────────────────────

    private static AgentToolMarketCatalogEntry EntryWithExes(params string[] exes) =>
        new() { Id = "x", Name = "X", DetectExes = exes.ToList() };

    [Fact]
    public void 探测_目录里存在声明的可执行_返回真()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_atm_bin_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "somename.cmd"), "@echo off\r\n");

            var entry = EntryWithExes("somename", "somename.cmd");
            Assert.True(AgentToolMarketService.DetectInstalled(entry, new[] { dir }));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 探测_目录里没有_返回假()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_atm_bin_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var entry = EntryWithExes("somename");
            Assert.False(AgentToolMarketService.DetectInstalled(entry, new[] { dir }));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 探测_条目未声明detectExes_一律返回假()
    {
        var entry = EntryWithExes();
        Assert.False(AgentToolMarketService.DetectInstalled(entry, new[] { "C:\\Windows" }));
    }

    // ── InstallAsync（npm/manual 分发） ────────────────────────────────

    [Fact]
    public async Task 安装_npm条目_委托指定包名()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd_atm_npm_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "npm.cmd"), "@echo off\r\n");
            string? seenArgs = null;
            AgentCliInstaller.CliRunner runner = (_, args) =>
            {
                seenArgs = args;
                return Task.FromResult(new AgentCliInstaller.ProcessOutcome(0, ""));
            };

            var entry = AgentToolMarketCatalog.Parse(CatalogJson).Tools[0]; // t1 = npm @scope/pkg-a
            var r = await AgentToolMarketService.InstallAsync(entry, runner, new[] { dir });

            Assert.True(r.Ok);
            Assert.Equal("install -g @scope/pkg-a", seenArgs);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task 安装_manual条目_不执行任何命令()
    {
        var ran = false;
        AgentCliInstaller.CliRunner runner = (_, _) =>
        {
            ran = true;
            return Task.FromResult(new AgentCliInstaller.ProcessOutcome(0, ""));
        };

        var entry = new AgentToolMarketCatalogEntry { Id = "manual", Name = "Manual Tool" };

        var r = await AgentToolMarketService.InstallAsync(entry, runner, new[] { "C:\\nonexistent-dir" });

        Assert.False(ran);
        Assert.False(r.Ok);
        Assert.Equal("", r.Command);
    }
}
