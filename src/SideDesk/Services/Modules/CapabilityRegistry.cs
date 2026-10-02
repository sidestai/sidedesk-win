using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SideDesk.Services.Modules;

/// <summary>
/// 宿主能力注册表（ADR-0019 §1 唯一判据源）的**运行时视图**：读
/// <c>resources/capabilities.v1.json</c>，提供握手期的能力子集校验。
///
/// <para><b>判据规则</b>：注册表条目是能力族（wildcard <c>timer.*</c>）或具体能力
/// （<c>pomodoro.state</c>）。声明的能力 c 匹配注册表条目 e 当且仅当 c == e，
/// 或 e 以 <c>.*</c> 结尾且 c 以其前缀开头。provides 额外要求：匹配条目的
/// provider 必须等于本模块 id（host 拥有的能力只能消费不能提供；他人拥有的不能抢——
/// 接管走 supersede，ADR-0019 §3，未实现）。</para>
///
/// <para><b>同判据两实现</b>：静态半在 check-module-manifest.ps1（仓库内清单），
/// 本类是运行时半（装进来的模块，握手时查）——改注册表形状必须两侧同步（ADR-0019 §5）。</para>
/// </summary>
public static class CapabilityRegistry
{
    private sealed record Entry(string Provider);

    private static readonly Lazy<Dictionary<string, Entry>> _entries = new(Load);

    public static IReadOnlyDictionary<string, string> Entries
    {
        get
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in _entries.Value) d[kv.Key] = kv.Value.Provider;
            return d;
        }
    }

    private static Dictionary<string, Entry> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "resources", "capabilities.v1.json");
        var doc = JsonDocument.Parse(File.ReadAllText(path));
        var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var caps = doc.RootElement.GetProperty("capabilities");
        foreach (var p in caps.EnumerateObject())
        {
            var provider = p.Value.TryGetProperty("provider", out var pv) ? pv.GetString() ?? "" : "";
            result[p.Name] = new Entry(provider);
        }
        return result;
    }

    /// <summary>声明的能力族是否覆盖具体方法（握手校验与 API Bus 调用期同判据）。</summary>
    public static bool DeclaredCovers(IReadOnlyList<string> declared, string method)
    {
        foreach (var d in declared)
        {
            if (d == method) return true;
            if (d.EndsWith(".*", StringComparison.Ordinal)
                && method.StartsWith(d[..^1], StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>声明的能力是否被注册表覆盖（精确相等，或被某能力族前缀覆盖）。</summary>
    public static bool IsCovered(string capability)
    {
        if (_entries.Value.ContainsKey(capability)) return true;
        foreach (var key in _entries.Value.Keys)
            if (key.EndsWith(".*", StringComparison.Ordinal)
                && capability.StartsWith(key[..^1], StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>
    /// 查某能力的提供方（未登记 → null）。用于接管确认 UI 展示「原提供方是谁」
    /// （ADR-0019 §3：#214 的确认交互必须让用户看到接管的是谁的能力）。
    /// </summary>
    public static string? ProviderOf(string capability)
    {
        if (_entries.Value.TryGetValue(capability, out var exact)) return exact.Provider;
        foreach (var kv in _entries.Value)
            if (kv.Key.EndsWith(".*", StringComparison.Ordinal)
                && capability.StartsWith(kv.Key[..^1], StringComparison.Ordinal))
                return kv.Value.Provider;
        return null;
    }

    /// <summary>
    /// 握手期校验（ADR-0018 §3 / ADR-0019 §2）：declared ⊆ 注册表；provided ⊆ 注册表
    /// **且 provider == moduleId**。返回错误消息列表（空 = 通过）——调用方决定失败形态
    /// （ModuleSidecarHost 的握手路径转 HandshakeRejected）。
    ///
    /// <para><b>接管（ADR-0019 §3，#214）</b>：<paramref name="supersedes"/> 里列出的能力允许
    /// provider 不是自己，但**必须有用户确认**——由 <paramref name="supersedeConsent"/> 回答
    /// 「该模块对该能力是否已获接管确认」。未确认时报 <c>capability_supersede_pending</c>，
    /// 与 <c>capability_not_declared</c> 区分开：前者是「声明了接管但没问用户」，后者是「根本没声明」。
    /// 确认查询由调用方注入——注册表保持无状态，不反向依赖授权存储（ADR-0019 §5 同判据两实现）。</para>
    /// </summary>
    public static IReadOnlyList<string> Validate(
        string moduleId,
        IReadOnlyList<string> declared,
        IReadOnlyList<string> provided,
        IReadOnlyList<string>? supersedes = null,
        Func<string, string, bool>? supersedeConsent = null)
    {
        var errors = new List<string>();
        var claims = new HashSet<string>(supersedes ?? Array.Empty<string>(), StringComparer.Ordinal);

        foreach (var c in declared)
            if (!IsCovered(c))
                errors.Add($"capability_not_declared: '{c}' 不在宿主能力注册表内（模块不得自行发明能力，ADR-0019 §1）");

        foreach (var c in provided)
        {
            if (!IsCovered(c))
            {
                errors.Add($"capability_not_declared: provides '{c}' 不在宿主能力注册表内");
                continue;
            }
            // 命中的注册表条目的 provider 必须就是本模块（host 拥有的只能消费；他人的不能抢）
            string? hit = null;
            if (_entries.Value.ContainsKey(c)) hit = c;
            else
                foreach (var key in _entries.Value.Keys)
                    if (key.EndsWith(".*", StringComparison.Ordinal) && c.StartsWith(key[..^1], StringComparison.Ordinal))
                    { hit = key; break; }
            var provider = hit != null ? _entries.Value[hit].Provider : "";
            if (provider == moduleId) continue;

            if (provider == "host")
            {
                errors.Add($"capability_not_declared: provides '{c}' 是宿主能力（只能消费，不能提供）");
                continue;
            }
            if (claims.Contains(c))
            {
                // 声明了接管：用户确认过才生效，否则「待确认」（不是「未声明」——UI 要能把这两种分开处理）
                if (supersedeConsent != null && supersedeConsent(moduleId, c)) continue;
                errors.Add($"capability_supersede_pending: provides '{c}' 的提供方是 '{provider}'，" +
                           "本模块声明接管但用户尚未确认（ADR-0019 §3）");
            }
            else
            {
                errors.Add($"capability_not_declared: provides '{c}' 的提供方是 '{provider}'，不是 '{moduleId}'（一个能力一个提供方）");
            }
        }

        // 声明了接管却没在 provides 里提供该能力 = 无意义声明（用户会看到一条永远不生效的接管）
        foreach (var c in claims)
            if (!provided.Any(p => string.Equals(p, c, StringComparison.Ordinal)))
                errors.Add($"capability_supersede_invalid: supersedes 声明了 '{c}' 但 provides 里没有它——接管需同时提供该能力");

        return errors;
    }
}
