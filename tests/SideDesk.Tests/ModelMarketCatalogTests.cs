using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideDesk.Services.Market;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ModelMarketCatalog 纯函数测试：Parse 容错、Filter 关键字、Sort 各键（缺失值沉底）。
/// </summary>
public class ModelMarketCatalogTests
{
    private const string CatalogJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-10-01T00:00:00Z",
        "models": [
            {
                "id": "m1",
                "providerId": "deepseek",
                "modelId": "deepseek-chat",
                "name": "DeepSeek V3",
                "nameI18n": null,
                "region": "cn",
                "ttftMs": 320,
                "tokensPerSec": 58.4,
                "priceInputPer1M": 0.27,
                "priceOutputPer1M": 1.10,
                "currency": "USD",
                "benchmarks": [ { "name": "MMLU", "score": 88.5 } ],
                "tags": ["coding"]
            },
            {
                "id": "m2",
                "providerId": "openai",
                "modelId": "gpt-4o-mini",
                "name": "GPT-4o mini",
                "region": "intl"
            }
        ]
    }
    """;

    // ── Parse ─────────────────────────────────────────────────────────

    [Fact]
    public void Parse_空文本_返回空目录()
    {
        Assert.Empty(ModelMarketCatalog.Parse("").Models);
        Assert.Empty(ModelMarketCatalog.Parse("   ").Models);
    }

    [Fact]
    public void Parse_坏JSON_返回空目录()
    {
        Assert.Empty(ModelMarketCatalog.Parse("{bad json").Models);
    }

    [Fact]
    public void Parse_正常_字段齐全且i18n容错()
    {
        var cat = ModelMarketCatalog.Parse(CatalogJson);

        Assert.Equal(2, cat.Models.Count);
        var m1 = cat.Models[0];
        Assert.Equal("deepseek", m1.ProviderId);
        Assert.Equal(320, m1.TtftMs);
        Assert.Equal(58.4, m1.TokensPerSec);
        // nameI18n null → 空字典容错
        Assert.NotNull(m1.NameI18n);
        // 缺省字段：数值可空为 null，benchmarks/tags 兜底空表
        var m2 = cat.Models[1];
        Assert.Null(m2.TtftMs);
        Assert.Empty(m2.Benchmarks);
        Assert.Empty(m2.Tags);
    }

    // ── Filter ────────────────────────────────────────────────────────

    [Fact]
    public void Filter_空关键字_返回全部()
    {
        var cat = ModelMarketCatalog.Parse(CatalogJson);
        Assert.Equal(2, ModelMarketCatalog.Filter(cat.Models, null).Count);
        Assert.Equal(2, ModelMarketCatalog.Filter(cat.Models, "  ").Count);
    }

    [Fact]
    public void Filter_按名称与厂商与标签匹配()
    {
        var cat = ModelMarketCatalog.Parse(CatalogJson);
        Assert.Single(ModelMarketCatalog.Filter(cat.Models, "deepseek"));
        Assert.Single(ModelMarketCatalog.Filter(cat.Models, "MINI"));
        Assert.Single(ModelMarketCatalog.Filter(cat.Models, "coding"));
        Assert.Empty(ModelMarketCatalog.Filter(cat.Models, "不存在的词"));
    }

    // ── Sort ──────────────────────────────────────────────────────────

    private static ModelMarketCatalogEntry Entry(string id, int? ttft = null,
        double? tps = null, double? priceIn = null, double? bench = null, string name = "")
        => new()
        {
            Id = id,
            Name = string.IsNullOrEmpty(name) ? id : name,
            TtftMs = ttft,
            TokensPerSec = tps,
            PriceInputPer1M = priceIn,
            Benchmarks = bench != null
                ? new List<ModelBenchmark> { new() { Name = "MMLU", Score = bench.Value } }
                : new List<ModelBenchmark>(),
        };

    [Fact]
    public void Sort_Default_保持原序()
    {
        var list = new List<ModelMarketCatalogEntry> { Entry("b", ttft: 500), Entry("a", ttft: 100) };
        var sorted = ModelMarketCatalog.Sort(list, ModelSortKey.Default);
        Assert.Equal(new[] { "b", "a" }, sorted.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Sort_Ttft_升序且缺失沉底()
    {
        var list = new List<ModelMarketCatalogEntry>
        {
            Entry("slow", ttft: 500),
            Entry("none"),
            Entry("fast", ttft: 100),
        };
        var sorted = ModelMarketCatalog.Sort(list, ModelSortKey.Ttft);
        Assert.Equal(new[] { "fast", "slow", "none" }, sorted.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Sort_Throughput_降序且缺失沉底()
    {
        var list = new List<ModelMarketCatalogEntry>
        {
            Entry("low", tps: 30),
            Entry("none"),
            Entry("high", tps: 200),
        };
        var sorted = ModelMarketCatalog.Sort(list, ModelSortKey.Throughput);
        Assert.Equal(new[] { "high", "low", "none" }, sorted.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Sort_PriceInput_升序且缺失沉底()
    {
        var list = new List<ModelMarketCatalogEntry>
        {
            Entry("exp", priceIn: 10),
            Entry("none"),
            Entry("cheap", priceIn: 0.1),
        };
        var sorted = ModelMarketCatalog.Sort(list, ModelSortKey.PriceInput);
        Assert.Equal(new[] { "cheap", "exp", "none" }, sorted.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Sort_Benchmark_取最高项降序()
    {
        var list = new List<ModelMarketCatalogEntry>
        {
            Entry("weak", bench: 70),
            Entry("none"),
            Entry("strong", bench: 90),
        };
        var sorted = ModelMarketCatalog.Sort(list, ModelSortKey.Benchmark);
        Assert.Equal(new[] { "strong", "weak", "none" }, sorted.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Sort_Name_按显示名称字母序()
    {
        var list = new List<ModelMarketCatalogEntry>
        {
            Entry("1", name: "Beta"),
            Entry("2", name: "alpha"),
        };
        var sorted = ModelMarketCatalog.Sort(list, ModelSortKey.Name);
        Assert.Equal(new[] { "2", "1" }, sorted.Select(e => e.Id).ToArray());
    }

    /// <summary>随包清单钉住（#678）：随包资源随构建拷进测试输出目录（check-wiring 保证进包），
    /// 这里按运行时同款路径读取并校验「中转优先」后的形状。</summary>
    [Fact]
    public void 随包清单_全为中转行且id唯一()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "resources", "model-market.json");
        Assert.True(File.Exists(path), $"随包清单缺失：{path}");
        var cat = ModelMarketCatalog.Parse(File.ReadAllText(path));

        Assert.Equal(12, cat.Models.Count);
        Assert.All(cat.Models, m => Assert.Equal("kth-relay", m.ProviderId));
        Assert.Equal(cat.Models.Count, cat.Models.Select(m => m.Id).Distinct().Count());
        // 实测性能数据必须齐备（市场按 TTFT/吞吐排序的输入）
        Assert.All(cat.Models, m =>
        {
            Assert.True(m.TtftMs is > 0 and < 60_000, $"{m.Id} ttftMs 异常");
            Assert.True(m.TokensPerSec is > 0 and < 500, $"{m.Id} tokensPerSec 异常");
        });
    }
}
