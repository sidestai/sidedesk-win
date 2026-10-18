using Newtonsoft.Json;
using SideDesk.Services.Plugins;

namespace SideDesk.Services.Market;

/// <summary>模型市场排序键（缺失值一律沉底，与升降序无关）</summary>
public enum ModelSortKey
{
    /// <summary>目录原始顺序</summary>
    Default,
    /// <summary>首 token 延迟，越低越好</summary>
    Ttft,
    /// <summary>每秒 token 数，越高越好</summary>
    Throughput,
    /// <summary>输入价格，越低越好</summary>
    PriceInput,
    /// <summary>输出价格，越低越好</summary>
    PriceOutput,
    /// <summary>公开跑分（取条目最高一项），越高越好</summary>
    Benchmark,
    /// <summary>按显示名称字母序</summary>
    Name
}

/// <summary>单条公开测评跑分（名称开放：MMLU / SWE-bench / HumanEval / GPQA 等）</summary>
public class ModelBenchmark
{
    [JsonProperty("name")]
    public string Name { get; set; } = "";

    [JsonProperty("score")]
    public double Score { get; set; }

    /// <summary>成绩来源标识（official / 第三方测评站点名等）</summary>
    [JsonProperty("source")]
    public string Source { get; set; } = "";

    [JsonProperty("url")]
    public string Url { get; set; } = "";
}

/// <summary>
/// 模型市场条目（与 resources/model-market.json / REST /api/model-market/list 字段对齐）。
/// 性能/价格/跑分只属于市场展示数据，不进 <see cref="Models.AIModelInfo"/>；
/// 经 <see cref="ProviderId"/> 关联 AIConfigService 内置厂商目录。
/// </summary>
public class ModelMarketCatalogEntry
{
    [JsonProperty("id")]
    public string Id { get; set; } = "";

    /// <summary>厂商 id，须命中 AIConfigService 内置目录才可一键应用</summary>
    [JsonProperty("providerId")]
    public string ProviderId { get; set; } = "";

    /// <summary>发给 API 的真实模型名；与厂商默认模型相同的条目即厂商默认款</summary>
    [JsonProperty("modelId")]
    public string ModelId { get; set; } = "";

    [JsonProperty("name")]
    public string Name { get; set; } = "";

    [JsonProperty("nameI18n")]
    public Dictionary<string, string>? NameI18n { get; set; }

    [JsonProperty("description")]
    public string Description { get; set; } = "";

    [JsonProperty("descriptionI18n")]
    public Dictionary<string, string>? DescriptionI18n { get; set; }

    /// <summary>区域：cn=国内 / intl=国际（用于筛选，与内置厂商目录同口径）</summary>
    [JsonProperty("region")]
    public string Region { get; set; } = "";

    /// <summary>首 token 延迟（毫秒）</summary>
    [JsonProperty("ttftMs")]
    public int? TtftMs { get; set; }

    /// <summary>输出吞吐（token/秒）</summary>
    [JsonProperty("tokensPerSec")]
    public double? TokensPerSec { get; set; }

    /// <summary>输入价格（每百万 token）</summary>
    [JsonProperty("priceInputPer1M")]
    public double? PriceInputPer1M { get; set; }

    /// <summary>输出价格（每百万 token）</summary>
    [JsonProperty("priceOutputPer1M")]
    public double? PriceOutputPer1M { get; set; }

    /// <summary>价格币种（USD / CNY 等）</summary>
    [JsonProperty("currency")]
    public string Currency { get; set; } = "USD";

    [JsonProperty("contextWindow")]
    public long? ContextWindow { get; set; }

    [JsonProperty("benchmarks")]
    public List<ModelBenchmark> Benchmarks { get; set; } = new();

    /// <summary>数据来源链接（官方文档/测评页）</summary>
    [JsonProperty("sourceUrl")]
    public string SourceUrl { get; set; } = "";

    /// <summary>数据更新日期（展示用，提醒时效性）</summary>
    [JsonProperty("updatedAt")]
    public string UpdatedAt { get; set; } = "";

    [JsonProperty("tags")]
    public List<string> Tags { get; set; } = new();

    /// <summary>按宿主当前语言解析的显示名称</summary>
    [JsonIgnore]
    public string DisplayName => PluginTextI18n.Resolve(NameI18n, Name);

    /// <summary>按宿主当前语言解析的显示描述</summary>
    [JsonIgnore]
    public string DisplayDescription => PluginTextI18n.Resolve(DescriptionI18n, Description);
}

/// <summary>
/// 模型市场目录信封（= model-market.json 同构文档）。
/// </summary>
public class ModelMarketCatalog
{
    [JsonProperty("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("generatedAt")]
    public string GeneratedAt { get; set; } = "";

    [JsonProperty("models")]
    public List<ModelMarketCatalogEntry> Models { get; set; } = new();

    /// <summary>解析清单文本；空值/解析异常返回空目录</summary>
    public static ModelMarketCatalog Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new ModelMarketCatalog();
        try
        {
            var cat = JsonConvert.DeserializeObject<ModelMarketCatalog>(json);
            if (cat == null) return new ModelMarketCatalog();
            foreach (var m in cat.Models)
            {
                m.NameI18n ??= new();
                m.DescriptionI18n ??= new();
                m.Benchmarks ??= new();
                m.Tags ??= new();
            }
            return cat;
        }
        catch
        {
            return new ModelMarketCatalog();
        }
    }

    /// <summary>按关键字过滤（名称/模型 id/厂商 id/描述/标签，大小写不敏感子串）</summary>
    public static List<ModelMarketCatalogEntry> Filter(
        IReadOnlyList<ModelMarketCatalogEntry> entries, string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return entries.ToList();
        var kw = keyword.Trim();
        return entries.Where(e =>
            Contains(e.Name, kw)
            || Contains(e.ModelId, kw)
            || Contains(e.ProviderId, kw)
            || Contains(e.Description, kw)
            || (e.NameI18n?.Values.Any(v => Contains(v, kw)) ?? false)
            || e.Tags.Any(t => Contains(t, kw))
        ).ToList();

        static bool Contains(string? s, string kw) =>
            !string.IsNullOrEmpty(s) && s.Contains(kw, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 排序：缺失值（null）一律沉底，与升降序无关；Default 保持目录原序。
    /// </summary>
    public static List<ModelMarketCatalogEntry> Sort(
        IReadOnlyList<ModelMarketCatalogEntry> entries, ModelSortKey key)
    {
        return key switch
        {
            // OrderBy(是否缺失) 把有值的排前，再按值升/降
            ModelSortKey.Ttft => entries.OrderBy(e => e.TtftMs == null).ThenBy(e => e.TtftMs).ToList(),
            ModelSortKey.Throughput => entries.OrderBy(e => e.TokensPerSec == null).ThenByDescending(e => e.TokensPerSec).ToList(),
            ModelSortKey.PriceInput => entries.OrderBy(e => e.PriceInputPer1M == null).ThenBy(e => e.PriceInputPer1M).ToList(),
            ModelSortKey.PriceOutput => entries.OrderBy(e => e.PriceOutputPer1M == null).ThenBy(e => e.PriceOutputPer1M).ToList(),
            ModelSortKey.Benchmark => entries.OrderBy(e => BestScore(e) == null).ThenByDescending(e => BestScore(e)).ToList(),
            ModelSortKey.Name => entries.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => entries.ToList(),
        };
    }

    /// <summary>条目最高一项跑分（无跑分返回 null）</summary>
    private static double? BestScore(ModelMarketCatalogEntry e)
        => e.Benchmarks.Count == 0 ? null : e.Benchmarks.Max(b => b.Score);
}
