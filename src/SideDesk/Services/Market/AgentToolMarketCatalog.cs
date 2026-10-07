using Newtonsoft.Json;
using SideDesk.Services.Plugins;

namespace SideDesk.Services.Market;

/// <summary>
/// 安装声明：kind = npm（可执行安装）/ manual（仅官网引导，GUI 安装器或 pip 包 v1 不代为执行）。
/// npm 安装的「说的 = 做的」：displayCommand 与实际执行的命令行由同一来源拼出。
/// </summary>
public class AgentToolInstall
{
    /// <summary>npm | manual（缺省 manual，宁可少做不可乱做）</summary>
    [JsonProperty("kind")]
    public string Kind { get; set; } = "manual";

    /// <summary>npm 全局包名（kind=npm 时必填）</summary>
    [JsonProperty("package")]
    public string Package { get; set; } = "";

    /// <summary>给人看的完整安装命令（确认框与真实执行共用）</summary>
    [JsonProperty("displayCommand")]
    public string DisplayCommand { get; set; } = "";

    [JsonIgnore]
    public bool IsNpm => string.Equals(Kind, "npm", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(Package);
}

/// <summary>
/// Agent 工具市场条目（与 resources/agent-tool-market.json / REST /api/agent-tool-market/list 字段对齐）。
/// detectExes 为本机安装探测锚点；channels/inGatewayRegistry 仅作展示口径，
/// 与 gateway AGENTS 注册表（gateway/src/registry.ts）互为镜像但互不驱动——市场不改动 agent 路由。
/// </summary>
public class AgentToolMarketCatalogEntry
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

    /// <summary>厂商/出品方（展示用）</summary>
    [JsonProperty("vendor")]
    public string Vendor { get; set; } = "";

    [JsonProperty("homepage")]
    public string Homepage { get; set; } = "";

    [JsonProperty("github")]
    public string Github { get; set; } = "";

    /// <summary>本机安装探测锚点（PATH 上的可执行名，含 .cmd 垫片）；空 = 不探测</summary>
    [JsonProperty("detectExes")]
    public List<string> DetectExes { get; set; } = new();

    [JsonProperty("install")]
    public AgentToolInstall Install { get; set; } = new();

    /// <summary>接入通道标签（cli / acp / mcp，展示口径对齐 gateway 通道能力矩阵）</summary>
    [JsonProperty("channels")]
    public List<string> Channels { get; set; } = new();

    /// <summary>是否已在 gateway AGENTS 注册表（展示「可接入编码工具」徽标，不驱动任何路由）</summary>
    [JsonProperty("inGatewayRegistry")]
    public bool InGatewayRegistry { get; set; }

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
/// Agent 工具市场目录信封（= agent-tool-market.json 同构文档）。
/// </summary>
public class AgentToolMarketCatalog
{
    [JsonProperty("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("generatedAt")]
    public string GeneratedAt { get; set; } = "";

    [JsonProperty("tools")]
    public List<AgentToolMarketCatalogEntry> Tools { get; set; } = new();

    /// <summary>解析清单文本；空值/解析异常返回空目录，集合字段兜底非空</summary>
    public static AgentToolMarketCatalog Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new AgentToolMarketCatalog();
        try
        {
            var cat = JsonConvert.DeserializeObject<AgentToolMarketCatalog>(json);
            if (cat == null) return new AgentToolMarketCatalog();
            foreach (var t in cat.Tools)
            {
                t.NameI18n ??= new();
                t.DescriptionI18n ??= new();
                t.DetectExes ??= new();
                t.Install ??= new();
                t.Channels ??= new();
                t.Tags ??= new();
            }
            return cat;
        }
        catch
        {
            return new AgentToolMarketCatalog();
        }
    }

    /// <summary>按关键字过滤（名称/id/厂商/描述/标签/通道，大小写不敏感子串）</summary>
    public static List<AgentToolMarketCatalogEntry> Filter(
        IReadOnlyList<AgentToolMarketCatalogEntry> entries, string? keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return entries.ToList();
        var kw = keyword.Trim();
        return entries.Where(e =>
            Contains(e.Name, kw)
            || Contains(e.Id, kw)
            || Contains(e.Vendor, kw)
            || Contains(e.Description, kw)
            || (e.NameI18n?.Values.Any(v => Contains(v, kw)) ?? false)
            || e.Tags.Any(t => Contains(t, kw))
            || e.Channels.Any(c => Contains(c, kw))
        ).ToList();

        static bool Contains(string? s, string kw) =>
            !string.IsNullOrEmpty(s) && s.Contains(kw, StringComparison.OrdinalIgnoreCase);
    }
}
