using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PluginMarketCatalog 纯函数测试：Parse / Merge / Filter / ComputeState。
/// </summary>
public class PluginMarketCatalogTests
{
    private static PluginMarketCatalogEntry MakeEntry(
        string id = "p1",
        string name = "测试插件",
        string version = "1.0.0",
        string? minHost = null,
        string? author = "作者",
        string? description = "描述",
        string source = "Remote")
        => new()
        {
            Id = id,
            Name = name,
            Version = version,
            MinHostVersion = minHost,
            Author = author ?? "",
            Description = description ?? "",
            Source = source,
        };

    // ── Parse ──────────────────────────────────────────────────────────

    [Fact]
    public void Parse_有效JSON_返回目录()
    {
        var json = """
        {
            "schemaVersion": 1,
            "generatedAt": "2026-10-05T12:00:00+08:00",
            "baseUrl": "",
            "plugins": [
                {
                    "id": "desk-pet",
                    "name": "桌宠",
                    "nameI18n": { "en": "Desk Pet" },
                    "version": "0.1.0",
                    "author": "SideDesk",
                    "mode": "html",
                    "apiVersion": 1,
                    "minHostVersion": "1.0.0",
                    "permissions": ["ai"],
                    "file": "desk-pet-0.1.0.zip",
                    "url": "",
                    "sha256": "abc123",
                    "sizeBytes": 16065
                }
            ]
        }
        """;
        var cat = PluginMarketCatalog.Parse(json);
        Assert.Equal(1, cat.SchemaVersion);
        Assert.Single(cat.Plugins);
        var e = cat.Plugins[0];
        Assert.Equal("desk-pet", e.Id);
        Assert.Equal("Desk Pet", e.NameI18n!["en"]);
        Assert.Contains("ai", e.Permissions);
    }

    [Fact]
    public void Parse_NameI18n为null_容错为空字典()
    {
        var json = """{ "plugins": [ { "id": "x", "name": "X", "nameI18n": null } ] }""";
        var cat = PluginMarketCatalog.Parse(json);
        Assert.NotNull(cat.Plugins[0].NameI18n);
        Assert.Empty(cat.Plugins[0].NameI18n!);
    }

    [Fact]
    public void Parse_空或异常_返回空目录()
    {
        Assert.Empty(PluginMarketCatalog.Parse("").Plugins);
        Assert.Empty(PluginMarketCatalog.Parse("{bad json").Plugins);
    }

    // ── Merge ─────────────────────────────────────────────────────────

    [Fact]
    public void Merge_按Id去重_远端优先()
    {
        var remote = new[] { MakeEntry("a", version: "2.0.0"), MakeEntry("b") };
        var samples = new[] { MakeEntry("a", version: "1.0.0", source: "Sample"), MakeEntry("c", source: "Sample") };

        var merged = PluginMarketCatalog.Merge(remote, samples);

        Assert.Equal(3, merged.Count);
        Assert.Equal("2.0.0", merged.First(e => e.Id == "a").Version); // remote 优先
        Assert.Contains(merged, e => e.Id == "c" && e.Source == "Sample");
    }

    // ── Filter ────────────────────────────────────────────────────────

    [Fact]
    public void Filter_空关键字_返回全部()
    {
        var entries = new[] { MakeEntry("a"), MakeEntry("b") };
        Assert.Equal(2, PluginMarketCatalog.Filter(entries, "").Count);
        Assert.Equal(2, PluginMarketCatalog.Filter(entries, null).Count);
    }

    [Fact]
    public void Filter_按名称子串_大小写不敏感()
    {
        var entries = new[] { MakeEntry("a", name: "Desk Pet"), MakeEntry("b", name: "Clock") };
        var result = PluginMarketCatalog.Filter(entries, "desk");
        Assert.Single(result);
        Assert.Equal("a", result[0].Id);
    }

    [Fact]
    public void Filter_按作者与描述()
    {
        var entries = new[] { MakeEntry("a", author: "SideDesk"), MakeEntry("b", description: "番茄钟工具") };
        Assert.Single(PluginMarketCatalog.Filter(entries, "番茄"));
        Assert.Single(PluginMarketCatalog.Filter(entries, "sidedesk"));
    }

    // ── ComputeState ──────────────────────────────────────────────────

    [Theory]
    [InlineData(null, "1.0.0", PluginMarketState.Installable)]
    [InlineData("", "1.0.0", PluginMarketState.Installable)]
    [InlineData("1.0.0", "1.0.0", PluginMarketState.UpToDate)]
    [InlineData("0.9.0", "1.0.0", PluginMarketState.UpdateAvailable)]
    [InlineData("1.1.0", "1.0.0", PluginMarketState.UpToDate)]   // 已装版本更高 → 也是最新（不回滚）
    public void ComputeState_安装与更新检测(string? installed, string marketVer, PluginMarketState expected)
    {
        var entry = MakeEntry(version: marketVer);
        Assert.Equal(expected, PluginMarketCatalog.ComputeState(entry, installed, "1.0.0"));
    }

    [Fact]
    public void ComputeState_宿主过低_优先返回HostTooOld()
    {
        var entry = MakeEntry(version: "1.0.0", minHost: "2.0.0");
        Assert.Equal(PluginMarketState.HostTooOld,
            PluginMarketCatalog.ComputeState(entry, null, "1.5.0"));
    }

    [Fact]
    public void ComputeState_宿主足够_正常返回()
    {
        var entry = MakeEntry(version: "1.0.0", minHost: "1.0.0");
        Assert.Equal(PluginMarketState.Installable,
            PluginMarketCatalog.ComputeState(entry, null, "1.0.0"));
    }
}
