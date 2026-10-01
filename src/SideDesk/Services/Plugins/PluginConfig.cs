using Newtonsoft.Json;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件 JSON 配置文件模型（对应 plugin.json）
/// </summary>
public class PluginConfig
{
    /// <summary>插件唯一标识</summary>
    [JsonProperty("id")]
    public string Id { get; set; } = "";

    /// <summary>插件显示名称</summary>
    [JsonProperty("name")]
    public string Name { get; set; } = "";

    /// <summary>多语言名称（语言代码 → 文本，如 {"en": "System Cleaner"}）；缺失时回落 <see cref="Name"/></summary>
    [JsonProperty("nameI18n")]
    public Dictionary<string, string> NameI18n { get; set; } = new();

    /// <summary>插件版本</summary>
    [JsonProperty("version")]
    public string Version { get; set; } = "1.0.0";

    /// <summary>插件描述</summary>
    [JsonProperty("description")]
    public string Description { get; set; } = "";

    /// <summary>多语言描述（语言代码 → 文本）；缺失时回落 <see cref="Description"/></summary>
    [JsonProperty("descriptionI18n")]
    public Dictionary<string, string> DescriptionI18n { get; set; } = new();

    /// <summary>作者</summary>
    [JsonProperty("author")]
    public string Author { get; set; } = "";

    /// <summary>入口 DLL 文件名（相对于插件目录）</summary>
    [JsonProperty("entry")]
    public string Entry { get; set; } = "";

    /// <summary>实现 ISideDeskPlugin 的完整类型名（命名空间.类名）</summary>
    [JsonProperty("pluginClass")]
    public string PluginClass { get; set; } = "";

    /// <summary>可选：松散 XAML 文件路径（相对于插件目录，若提供则优先用 XamlReader 加载 UI）</summary>
    [JsonProperty("xaml")]
    public string? Xaml { get; set; }

    /// <summary>
    /// 插件图标：推荐插件目录内 .svg 相对路径（宿主矢量渲染并随主题填色，issue #200）；
    /// 存量插件允许 emoji（仅按文本渲染，不新增——红线 #10）。空值/文件缺失时宿主渲染内置矢量拼图，不显示路径文字。
    /// </summary>
    [JsonProperty("icon")]
    public string Icon { get; set; } = "";

    /// <summary>最低宿主版本要求</summary>
    [JsonProperty("minHostVersion")]
    public string? MinHostVersion { get; set; }

    /// <summary>是否启用</summary>
    [JsonProperty("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>加载模式："native"（默认，DLL 插件）或 "html"（HTML 组件模式，经 WebView2 沙箱加载）</summary>
    [JsonProperty("mode")]
    public string Mode { get; set; } = "native";

    /// <summary>HTML 模式的模块页文件（相对于插件目录）</summary>
    [JsonProperty("moduleHtml")]
    public string? ModuleHtml { get; set; }

    /// <summary>HTML 模式的设置页文件（可选，相对于插件目录；提供后设置页出现「设置」入口）</summary>
    [JsonProperty("settingsHtml")]
    public string? SettingsHtml { get; set; }

    /// <summary>声明式权限列表（预留字段，当前版本不做强制网关）</summary>
    [JsonProperty("permissions")]
    public List<string> Permissions { get; set; } = new();

    /// <summary>插件依赖的宿主 API 版本（当前宿主支持 1；未知版本拒绝加载）</summary>
    [JsonProperty("apiVersion")]
    public int ApiVersion { get; set; } = 1;

    /// <summary>插件所在目录（扫描时填充，不参与序列化）</summary>
    [JsonIgnore]
    public string? SourceDirectory { get; set; }

    /// <summary>按宿主当前语言解析的显示名称（nameI18n 精确匹配 → 区域变体前缀匹配 → 回落 Name）</summary>
    [JsonIgnore]
    public string DisplayName => ResolveI18n(NameI18n, Name);

    /// <summary>按宿主当前语言解析的显示描述（descriptionI18n 精确匹配 → 区域变体前缀匹配 → 回落 Description）</summary>
    [JsonIgnore]
    public string DisplayDescription => ResolveI18n(DescriptionI18n, Description);

    /// <summary>
    /// 多语言字段解析：先按 Lang.Current 精确匹配（如 en），再按前缀匹配区域变体
    /// （词典键 zh 可命中宿主语言 zh-CN/zh-TW），均无则回落默认字段。
    /// </summary>
    private static string ResolveI18n(Dictionary<string, string>? map, string fallback)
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

/// <summary>
/// 已加载的插件实例信息
/// </summary>
public class LoadedPlugin
{
    public PluginConfig Config { get; set; } = null!;
    public ISideDeskPlugin Instance { get; set; } = null!;
    public string PluginDirectory { get; set; } = "";
    /// <summary>加载上下文（用于卸载时释放 DLL 文件锁）</summary>
    internal System.Runtime.Loader.AssemblyLoadContext? LoadContext { get; set; }
    /// <summary>追踪由此插件创建的 UI 元素（卸载时需从可视化树移除）</summary>
    internal List<WeakReference<System.Windows.UIElement>> CreatedUIElements { get; } = new();
}
