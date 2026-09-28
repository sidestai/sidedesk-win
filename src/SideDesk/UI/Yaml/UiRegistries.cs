using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SideDesk.UI.Yaml;

/// <summary>
/// 节点与令牌注册表（ADR-0017 §2）的**运行期视图**：读 <c>resources/ui/nodes.v1.json</c>
/// 与 <c>tokens.v1.json</c>。
///
/// <para><b>为什么是产品代码而不是测试夹具</b>：第三方模块提交的 YAML 不进仓库，
/// 静态门禁够不着它 —— 运行期必须按**同一份**注册表再校验一次。CI 与运行期共用本类，
/// 是"注册表是唯一判据源"这句的落实方式。</para>
///
/// <para>加载失败（文件缺失/损坏）**抛异常**而不是回落空表：空表会让所有 YAML
/// 都因"未知节点"被拒，症状离现场很远。宁可启动时大声失败。</para>
/// </summary>
public sealed class UiRegistries
{
    /// <summary>YAML 声明的版本闸；不认识的值一律拒绝渲染，不静默降级</summary>
    public const string DocumentSchema = "sideui/v1";

    private readonly Dictionary<string, NodeSpec> _nodes;
    private readonly Dictionary<string, HashSet<string>> _tokens;

    public IReadOnlyDictionary<string, NodeSpec> Nodes => _nodes;

    /// <summary>按 token 类别取语义名集合（<c>brush</c> / <c>color</c> / <c>font</c> / <c>radius</c>）</summary>
    public IReadOnlyCollection<string> TokensOf(string kind) =>
        _tokens.TryGetValue(kind, out var set) ? set : Array.Empty<string>();

    /// <summary>注册表里出现过的全部属性名（props ∪ bindable）—— 用于"拼错的属性名"检测</summary>
    public IReadOnlyCollection<string> AllPropNames { get; }

    private UiRegistries(Dictionary<string, NodeSpec> nodes, Dictionary<string, HashSet<string>> tokens)
    {
        _nodes = nodes;
        _tokens = tokens;
        AllPropNames = nodes.Values
            .SelectMany(n => n.Props.Keys.Concat(n.Bindable))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>从 ui 资源目录加载（通常 <c>{BaseDirectory}/resources/ui</c>）。</summary>
    public static UiRegistries Load(string uiResourceDir)
    {
        var nodes = ParseNodes(File.ReadAllText(Path.Combine(uiResourceDir, "nodes.v1.json")));
        var tokens = ParseTokens(File.ReadAllText(Path.Combine(uiResourceDir, "tokens.v1.json")));
        return new UiRegistries(nodes, tokens);
    }

    // ---------- 解析 ----------

    private static Dictionary<string, NodeSpec> ParseNodes(string json)
    {
        var root = JObject.Parse(json);
        var result = new Dictionary<string, NodeSpec>(StringComparer.Ordinal);
        foreach (var p in (JObject)root["nodes"]!)
        {
            var props = new Dictionary<string, PropSpec>(StringComparer.Ordinal);
            if (p.Value?["props"] is JObject propsObj)
            {
                foreach (var q in propsObj)
                {
                    // 值有两种形状：字符串（kind 名）或 { kind, values }
                    if (q.Value is JObject spec)
                    {
                        var kind = (string?)spec["kind"] ?? "";
                        var choices = (spec["values"] as JArray)?.Select(v => (string?)v ?? "").ToArray()
                                      ?? Array.Empty<string>();
                        props[q.Key] = new PropSpec(kind, choices);
                    }
                    else
                    {
                        props[q.Key] = new PropSpec((string?)q.Value ?? "", Array.Empty<string>());
                    }
                }
            }
            var bindable = (p.Value?["bindable"] as JObject)?.Properties().Select(x => x.Name).ToArray()
                           ?? Array.Empty<string>();
            var events = (p.Value?["events"] as JArray)?.Select(v => (string?)v ?? "").ToArray()
                         ?? Array.Empty<string>();
            var required = (p.Value?["requires"] as JObject)?.Properties()
                           .SelectMany(x => (x.Value as JArray)?.Select(v => $"{x.Name}:{(string?)v}") ?? Enumerable.Empty<string>())
                           .ToArray() ?? Array.Empty<string>();
            result[p.Key] = new NodeSpec(
                p.Key, props, bindable, events,
                Children: p.Value?["children"]?.Value<bool>() ?? false,
                Required: required);
        }
        return result;
    }

    private static Dictionary<string, HashSet<string>> ParseTokens(string json)
    {
        var root = JObject.Parse(json);
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var section in new[] { "brush", "color", "font", "radius", "other" })
        {
            if (root[section] is JObject obj)
                result[section] = obj.Properties().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        }
        return result;
    }
}

/// <summary>一个节点类型的声明（来自 <c>nodes.v1.json</c>）</summary>
public sealed record NodeSpec(
    string Type,
    IReadOnlyDictionary<string, PropSpec> Props,
    IReadOnlyCollection<string> Bindable,
    IReadOnlyCollection<string> Events,
    bool Children,
    IReadOnlyCollection<string> Required);

/// <summary>一个属性的值契约。<paramref name="Kind"/> 取 <c>nodes.v1.json</c> 的 propKinds</summary>
public sealed record PropSpec(string Kind, IReadOnlyCollection<string> Choices);
