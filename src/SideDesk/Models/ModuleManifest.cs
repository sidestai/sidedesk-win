namespace SideDesk.Models;

using System.Collections.Generic;
using Newtonsoft.Json;

/// <summary>
/// 第三方模块清单（<c>module.json</c>，模块 zip 包的根声明）。
///
/// <para>与仓内随包模块的差别：随包模块的 id/能力来自**契约生成常量**（contracts/&lt;m&gt;/v1/gen），
/// 第三方模块够不着那些常量，故身份与能力声明全部落在本清单里——安装期由宿主按同一份判据复检
/// （ADR-0019 §5「静态查仓库里的、运行时查装进来的」）。</para>
/// </summary>
public sealed class ModuleManifest
{
    /// <summary>模块 id（目录名 / 虚拟主机名 / 授权记账键；小写字母数字与连字符）</summary>
    [JsonProperty("id")]
    public string Id { get; set; } = "";

    /// <summary>显示名称</summary>
    [JsonProperty("name")]
    public string Name { get; set; } = "";

    /// <summary>多语言名称（语言代码 → 文本），缺失回落 <see cref="Name"/></summary>
    [JsonProperty("nameI18n")]
    public Dictionary<string, string> NameI18n { get; set; } = new();

    /// <summary>模块版本</summary>
    [JsonProperty("version")]
    public string Version { get; set; } = "1.0.0";

    /// <summary>描述</summary>
    [JsonProperty("description")]
    public string Description { get; set; } = "";

    /// <summary>多语言描述（语言代码 → 文本），缺失回落 <see cref="Description"/></summary>
    [JsonProperty("descriptionI18n")]
    public Dictionary<string, string> DescriptionI18n { get; set; } = new();

    /// <summary>作者</summary>
    [JsonProperty("author")]
    public string Author { get; set; } = "";

    /// <summary>入口可执行文件名（相对模块目录；宿主按 modules/&lt;id&gt;/ 约定定位）</summary>
    [JsonProperty("entry")]
    public string Entry { get; set; } = "";

    /// <summary>声明消费的能力族（消费面，ADR-0019 §1；授权判据在 ModuleApiBus 一处）</summary>
    [JsonProperty("capabilities")]
    public List<string> Capabilities { get; set; } = new();

    /// <summary>声明提供的能力（提供面；条目的 provider 必须等于本模块 id）</summary>
    [JsonProperty("provides")]
    public List<string> Provides { get; set; } = new();

    /// <summary>声明接管的旧提供方能力（ADR-0019 §3 / supersede）</summary>
    [JsonProperty("supersedes")]
    public List<string> Supersedes { get; set; } = new();

    /// <summary>图标：模块目录内 .svg 相对路径（推荐；宿主矢量渲染随主题填色）</summary>
    [JsonProperty("icon")]
    public string Icon { get; set; } = "";

    /// <summary>最低宿主版本</summary>
    [JsonProperty("minHostVersion")]
    public string? MinHostVersion { get; set; }

    /// <summary>依赖的宿主模块 API 版本（当前宿主支持 1）</summary>
    [JsonProperty("apiVersion")]
    public int ApiVersion { get; set; } = 1;

    /// <summary>模块所在目录（扫描时填充，不参与序列化）</summary>
    [JsonIgnore]
    public string? SourceDirectory { get; set; }

    /// <summary>按宿主当前语言解析的显示名称（精确匹配 → 区域前缀匹配 → 回落 Name）</summary>
    [JsonIgnore]
    public string DisplayName => Services.Plugins.PluginTextI18n.Resolve(NameI18n, Name);

    /// <summary>按宿主当前语言解析的显示描述</summary>
    [JsonIgnore]
    public string DisplayDescription => Services.Plugins.PluginTextI18n.Resolve(DescriptionI18n, Description);
}
