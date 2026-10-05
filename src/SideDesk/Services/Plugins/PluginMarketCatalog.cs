using Newtonsoft.Json;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 市场条目安装状态（供 UI 徽标/按钮切换）
/// </summary>
public enum PluginMarketState
{
    /// <summary>未安装，可安装</summary>
    Installable,
    /// <summary>已安装且有更新</summary>
    UpdateAvailable,
    /// <summary>已安装且已是最新</summary>
    UpToDate,
    /// <summary>宿主版本不足，禁止安装</summary>
    HostTooOld
}

/// <summary>
/// 市场条目模型（与 market-index.json / REST /api/plugin-market/list 字段对齐）。
/// </summary>
public class PluginMarketCatalogEntry
{
    [JsonProperty("id")]
    public string Id { get; set; } = "";

    [JsonProperty("name")]
    public string Name { get; set; } = "";

    [JsonProperty("nameI18n")]
    public Dictionary<string, string>? NameI18n { get; set; }

    [JsonProperty("description")]
    public string Description { get; set; } = "";

    [JsonProperty("descriptionI18n")]
    public Dictionary<string, string>? DescriptionI18n { get; set; }

    [JsonProperty("author")]
    public string Author { get; set; } = "";

    [JsonProperty("version")]
    public string Version { get; set; } = "0.0.0";

    [JsonProperty("mode")]
    public string Mode { get; set; } = "native";

    [JsonProperty("apiVersion")]
    public int ApiVersion { get; set; } = 1;

    [JsonProperty("minHostVersion")]
    public string? MinHostVersion { get; set; }

    [JsonProperty("permissions")]
    public List<string> Permissions { get; set; } = new();

    [JsonProperty("file")]
    public string File { get; set; } = "";

    [JsonProperty("url")]
    public string Url { get; set; } = "";

    [JsonProperty("sha256")]
    public string Sha256 { get; set; } = "";

    [JsonProperty("sizeBytes")]
    public long SizeBytes { get; set; }

    /// <summary>数据来源：Remote（远端市场）/ Sample（随包样例）</summary>
    [JsonIgnore]
    public string Source { get; set; } = "Remote";

    /// <summary>按宿主当前语言解析的显示名称</summary>
    [JsonIgnore]
    public string DisplayName => PluginTextI18n.Resolve(NameI18n, Name);

    /// <summary>按宿主当前语言解析的显示描述</summary>
    [JsonIgnore]
    public string DisplayDescription => PluginTextI18n.Resolve(DescriptionI18n, Description);
}

/// <summary>
/// 市场目录信封（= market-index.json 同构文档）。
/// </summary>
public class PluginMarketCatalog
{
    [JsonProperty("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("generatedAt")]
    public string GeneratedAt { get; set; } = "";

    [JsonProperty("baseUrl")]
    public string BaseUrl { get; set; } = "";

    [JsonProperty("plugins")]
    public List<PluginMarketCatalogEntry> Plugins { get; set; } = new();

    /// <summary>解析 market-index.json 文本；空值/解析异常返回空目录</summary>
    public static PluginMarketCatalog Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new PluginMarketCatalog();
        try
        {
            var cat = JsonConvert.DeserializeObject<PluginMarketCatalog>(json);
            if (cat == null) return new PluginMarketCatalog();
            // nameI18n null → 空字典容错（pack-plugins 曾生成 null）
            foreach (var p in cat.Plugins)
            {
                p.NameI18n ??= new();
                p.DescriptionI18n ??= new();
            }
            return cat;
        }
        catch
        {
            return new PluginMarketCatalog();
        }
    }

    /// <summary>合并两个目录，按 Id 去重（remote 优先）</summary>
    public static List<PluginMarketCatalogEntry> Merge(
        IReadOnlyList<PluginMarketCatalogEntry> remote,
        IReadOnlyList<PluginMarketCatalogEntry> samples)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<PluginMarketCatalogEntry>();
        foreach (var e in remote)
        {
            if (seen.Add(e.Id)) result.Add(e);
        }
        foreach (var e in samples)
        {
            if (seen.Add(e.Id)) result.Add(e);
        }
        return result;
    }

    /// <summary>按关键字过滤（name/nameI18n/description/author/id，大小写不敏感子串）</summary>
    public static List<PluginMarketCatalogEntry> Filter(
        IReadOnlyList<PluginMarketCatalogEntry> entries, string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return entries.ToList();
        var kw = keyword.Trim();
        return entries.Where(e =>
            Contains(e.Name, kw)
            || Contains(e.Id, kw)
            || Contains(e.Author, kw)
            || Contains(e.Description, kw)
            || (e.NameI18n?.Values.Any(v => Contains(v, kw)) ?? false)
        ).ToList();

        static bool Contains(string? s, string kw) =>
            !string.IsNullOrEmpty(s) && s.Contains(kw, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 计算条目安装状态：installedVersion 为 null/空 → 可装；否则比较版本。
    /// hostVersion 不足 minHostVersion 时优先返回 HostTooOld。
    /// </summary>
    public static PluginMarketState ComputeState(
        PluginMarketCatalogEntry entry, string? installedVersion, string? hostVersion)
    {
        if (!string.IsNullOrEmpty(entry.MinHostVersion)
            && PluginVersion.Compare(hostVersion, entry.MinHostVersion) < 0)
            return PluginMarketState.HostTooOld;

        if (string.IsNullOrEmpty(installedVersion))
            return PluginMarketState.Installable;

        return PluginVersion.IsNewer(entry.Version, installedVersion)
            ? PluginMarketState.UpdateAvailable
            : PluginMarketState.UpToDate;
    }
}

/// <summary>
/// 多语言字段解析工具（从 PluginConfig.ResolveI18n 抽出，供 PluginConfig 与 PluginMarketCatalogEntry 共用）。
/// 先按 Lang.Current 精确匹配，再按前缀匹配区域变体（zh → zh-CN/zh-TW），均无则回落。
/// </summary>
internal static class PluginTextI18n
{
    internal static string Resolve(Dictionary<string, string>? map, string fallback)
    {
        if (map == null || map.Count == 0) return fallback;
        var lang = Framework.Lang.Current;
        if (map.TryGetValue(lang, out var exact) && !string.IsNullOrWhiteSpace(exact)) return exact;
        foreach (var kv in map)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key)
                && lang.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(kv.Value))
                return kv.Value;
        }
        return fallback;
    }
}
