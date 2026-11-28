using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块授权存储（ADR-0019 §2 第一时刻「安装期授权」的持久化层，#163/#214）：
/// <c>%LocalAppData%\SideDesk\module-authorizations.json</c>，机器级用户决定——**不进云同步**。
///
/// <para>v1 语义（诚实标注）：随包官方模块（pomodoro）**缺省视为已授权**（ADR-0019 §6
/// 「v1 只支持可信模块」）；第三方模块缺省 = undecided = 运行时恒拒（fail-closed）。</para>
///
/// <para>授权的不是「模块能不能跑」，而是它声明的能力族——运行时按族逐方法检查
/// （<see cref="ModuleApiBus"/> 调用时刻）。</para>
///
/// <para><b>接管确认</b>（ADR-0019 §3，#214）与模块授权同文件、不同段：
/// 一个能力只能有一个提供方；第二个声明同名者被拒，**除非**它显式 <c>supersedes</c> 该能力
/// 且用户在此确认接管。确认记录落在 <c>supersedes</c> 段，同时触发
/// <see cref="Superseded"/> 事件通知旧提供方（v1 的通知形态 = 事件 + 审计日志）。</para>
/// </summary>
public static class ModuleAuthorizationStore
{
    /// <summary>测试缝隙（ADR-0003 模式：属性形态——ref 程序集剥字段）。</summary>
    internal static string? DirOverride;

    private static string FilePath => Path.Combine(
        DirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SideDesk", "module-authorizations.json");

    /// <summary>单个模块的授权状态。</summary>
    public sealed record ModuleGrant(string Status, IReadOnlyList<string> GrantedFamilies, string DecidedAt)
    {
        public const string Granted = "granted";
        public const string Denied = "denied";
    }

    /// <summary>接管确认记录（ADR-0019 §3）：本模块接管了某能力，原提供方是谁。</summary>
    public sealed record SupersedeConsent(string Capability, string PreviousProvider, string DecidedAt);

    /// <summary>未决状态的对外名称（无记录 = undecided = fail-closed）。</summary>
    public const string Undecided = "undecided";

    /// <summary>
    /// 旧提供方被接管的通知（ADR-0019 §3「旧提供方被通知」）。
    /// 参数：接管方 moduleId、被接管的能力、原提供方 moduleId。v1 形态 = 事件 + 审计日志；
    /// 模块侧真正「让位」的协议动作留待模块 SDK 定型（ADR-0019「未决」）。
    /// </summary>
    public static event Action<string, string, string>? Superseded;

    private static readonly object _lock = new();

    /// <summary>读取模块授权（无记录 → null；调用方决定缺省语义——官方模块 = 视为已授权）。</summary>
    public static ModuleGrant? Get(string moduleId)
    {
        lock (_lock)
        {
            var modules = LoadSection("modules");
            if (!modules.TryGetValue(moduleId, out var o)) return null;
            var status = o.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
            var families = new List<string>();
            if (o.TryGetProperty("grantedFamilies", out var gf) && gf.ValueKind == JsonValueKind.Array)
                foreach (var f in gf.EnumerateArray())
                    if (f.GetString() is { } g) families.Add(g);
            var at = o.TryGetProperty("decidedAt", out var da) ? da.GetString() ?? "" : "";
            return new ModuleGrant(status, families, at);
        }
    }

    /// <summary>对外状态名（UI/审计用）：无记录 = <see cref="Undecided"/>（fail-closed）。</summary>
    public static string StatusOf(string moduleId) => Get(moduleId)?.Status ?? Undecided;

    /// <summary>写授权决定（安装 UI / 设置页调用）。</summary>
    public static void Set(string moduleId, string status, IReadOnlyList<string> grantedFamilies)
    {
        lock (_lock)
        {
            var modules = LoadRawSection("modules");
            modules[moduleId] = JsonSerializer.SerializeToElement(new
            {
                status,
                grantedFamilies,
                decidedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            });
            Save(modules, LoadRawSection("supersedes"), LoadRawSection("httpDomains"));
        }
    }

    /// <summary>
    /// 官方随包模块的授权种子（v1 trust 口径，ADR-0019 §6）：无记录即授予其声明的能力族。
    /// 第三方模块不走这里——缺省 = undecided = 运行时恒拒（fail-closed）。
    /// </summary>
    public static void EnsureSeeded(string moduleId, IReadOnlyList<string> grantedFamilies)
    {
        if (Get(moduleId) != null) return;
        Set(moduleId, ModuleGrant.Granted, grantedFamilies);
    }

    /// <summary>
    /// 抹除一个模块的全部记账（卸载时调用）：授权决定 + 接管确认 + HTTP 域授权。
    /// 与插件「卸载保留数据」不同，模块卸载**即清账**——否则同名模块重装会继承前一个的授权，
    /// 「安装期授权」就形同虚设。
    /// </summary>
    public static void Remove(string moduleId)
    {
        lock (_lock)
        {
            var modules = LoadRawSection("modules");
            var supersedes = LoadRawSection("supersedes");
            var httpDomains = LoadRawSection("httpDomains");
            modules.Remove(moduleId);
            supersedes.Remove(moduleId);
            httpDomains.Remove(moduleId);
            Save(modules, supersedes, httpDomains);
        }
        Framework.RuntimeLog.Info("Modules", $"[auth] 模块 {moduleId} 的授权记账已随卸载抹除");
    }

    // ---------- 接管确认（ADR-0019 §3，#214） ----------

    /// <summary>查接管确认（无记录 → null）。</summary>
    public static SupersedeConsent? GetSupersedeConsent(string moduleId, string capability)
    {
        lock (_lock)
        {
            foreach (var c in ListSupersedeConsentsCore(moduleId))
                if (string.Equals(c.Capability, capability, StringComparison.Ordinal)) return c;
            return null;
        }
    }

    /// <summary>列出某模块的全部接管确认。</summary>
    public static IReadOnlyList<SupersedeConsent> ListSupersedeConsents(string moduleId)
    {
        lock (_lock) { return ListSupersedeConsentsCore(moduleId); }
    }

    /// <summary>
    /// 记录一次接管确认并通知旧提供方。**这是 supersede 生效的唯一开关**——
    /// 调用方（安装期授权 UI）必须已获得用户明示同意。
    /// </summary>
    public static void SetSupersedeConsent(string moduleId, string capability, string previousProvider)
    {
        lock (_lock)
        {
            var supersedes = LoadRawSection("supersedes");
            var list = new List<JsonElement>();
            if (supersedes.TryGetValue(moduleId, out var existing) && existing.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in existing.EnumerateArray())
                {
                    // 幂等：同一能力重复确认只更新（保留其余条目）
                    var cap = e.TryGetProperty("capability", out var c) ? c.GetString() ?? "" : "";
                    if (string.Equals(cap, capability, StringComparison.Ordinal)) continue;
                    list.Add(e.Clone());
                }
            }
            list.Add(JsonSerializer.SerializeToElement(new
            {
                capability,
                previousProvider,
                decidedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            }));
            supersedes[moduleId] = JsonSerializer.SerializeToElement(list);
            Save(LoadRawSection("modules"), supersedes, LoadRawSection("httpDomains"));
        }

        Framework.RuntimeLog.Warn("Modules",
            $"[supersede] 用户确认由 {moduleId} 接管 '{capability}'（原提供方 {previousProvider}）：" +
            "旧提供方应停止再提供该能力");
        // 通知在锁外触发：订阅方可能回到 UI 线程或再次读 store，持锁回调易自锁
        try { Superseded?.Invoke(moduleId, capability, previousProvider); }
        catch (Exception ex) { Framework.RuntimeLog.Warn("Modules", $"[supersede] 通知订阅方失败：{ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>撤销接管确认（旧提供方恢复提供权）。</summary>
    public static void RevokeSupersedeConsent(string moduleId, string capability)
    {
        lock (_lock)
        {
            var supersedes = LoadRawSection("supersedes");
            if (!supersedes.TryGetValue(moduleId, out var existing) || existing.ValueKind != JsonValueKind.Array) return;
            var list = new List<JsonElement>();
            foreach (var e in existing.EnumerateArray())
            {
                var cap = e.TryGetProperty("capability", out var c) ? c.GetString() ?? "" : "";
                if (string.Equals(cap, capability, StringComparison.Ordinal)) continue;
                list.Add(e.Clone());
            }
            supersedes[moduleId] = JsonSerializer.SerializeToElement(list);
            Save(LoadRawSection("modules"), supersedes, LoadRawSection("httpDomains"));
        }
        Framework.RuntimeLog.Info("Modules", $"[supersede] 已撤销 {moduleId} 对 '{capability}' 的接管确认");
    }

    private static List<SupersedeConsent> ListSupersedeConsentsCore(string moduleId)
    {
        var result = new List<SupersedeConsent>();
        var supersedes = LoadSection("supersedes");
        if (!supersedes.TryGetValue(moduleId, out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var cap = e.TryGetProperty("capability", out var c) ? c.GetString() ?? "" : "";
            if (string.IsNullOrEmpty(cap)) continue;
            var prev = e.TryGetProperty("previousProvider", out var p) ? p.GetString() ?? "" : "";
            var at = e.TryGetProperty("decidedAt", out var d) ? d.GetString() ?? "" : "";
            result.Add(new SupersedeConsent(cap, prev, at));
        }
        return result;
    }

    // ---------- 出网域名授权（ADR-0028 / #292） ----------

    /// <summary>
    /// 该模块是否被授权出站到 <paramref name="host"/> —— **不可信层的唯一判据**
    /// （<see cref="ModuleApiBus.InvokeAsync"/> 的出网闸只查这一处）。无记录 / 空清单 → false（fail-closed）。
    /// </summary>
    public static bool IsHttpDomainGranted(string moduleId, string host)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || string.IsNullOrWhiteSpace(host)) return false;
        lock (_lock)
        {
            foreach (var pattern in ListHttpDomainsCore(moduleId))
                if (HostMatches(pattern, host)) return true;
            return false;
        }
    }

    /// <summary>
    /// 授权一个出站主机（安装期授权 UI / 设置页调用 —— **调用方须已获得用户明示同意**）。
    /// 支持精确主机（<c>api.example.com</c>）与子域通配（<c>*.example.com</c>，覆盖子域、
    /// 不覆盖父域与他域，与 TLS 通配同语义）。幂等：重复授权同一主机不产生重复条目。
    /// </summary>
    public static void GrantHttpDomain(string moduleId, string host)
    {
        var pattern = NormalizeHost(host);
        if (pattern.Length == 0) throw new ArgumentException("出站主机不能为空", nameof(host));
        lock (_lock)
        {
            var list = ListHttpDomainsCore(moduleId);
            if (!list.Any(h => string.Equals(h, pattern, StringComparison.OrdinalIgnoreCase)))
                list.Add(pattern);
            WriteHttpDomains(moduleId, list);
        }
        Framework.RuntimeLog.Info("Modules", $"[egress] 已授权 {moduleId} 出站到 '{pattern}'（ADR-0028）");
    }

    /// <summary>撤销一个出站主机授权（可逆：用户决定必须能反悔，与接管确认同族）。</summary>
    public static void RevokeHttpDomain(string moduleId, string host)
    {
        var pattern = NormalizeHost(host);
        lock (_lock)
        {
            var list = ListHttpDomainsCore(moduleId)
                .Where(h => !string.Equals(h, pattern, StringComparison.OrdinalIgnoreCase)).ToList();
            WriteHttpDomains(moduleId, list);
        }
        Framework.RuntimeLog.Info("Modules", $"[egress] 已撤销 {moduleId} 出站到 '{pattern}'");
    }

    /// <summary>列出某模块已授权的主机（授权 UI 展示 / 诊断用）。</summary>
    public static IReadOnlyList<string> ListHttpDomains(string moduleId)
    {
        lock (_lock) { return ListHttpDomainsCore(moduleId); }
    }

    private static List<string> ListHttpDomainsCore(string moduleId)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(moduleId)) return result;
        var section = LoadSection("httpDomains");
        if (!section.TryGetValue(moduleId, out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
        foreach (var e in arr.EnumerateArray())
            if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } s)
                result.Add(s);
        return result;
    }

    private static void WriteHttpDomains(string moduleId, List<string> patterns)
    {
        var httpDomains = LoadRawSection("httpDomains");
        httpDomains[moduleId] = JsonSerializer.SerializeToElement(patterns);
        Save(LoadRawSection("modules"), LoadRawSection("supersedes"), httpDomains);
    }

    /// <summary>归一：去空白、小写、剥掉可选的 scheme 与路径（用户可能整条 URL 贴进来）。</summary>
    private static string NormalizeHost(string host)
    {
        var h = (host ?? "").Trim().ToLowerInvariant();
        if (h.Length == 0) return "";
        if (h.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(h, UriKind.Absolute, out var uri)) h = uri.Host;
        var slash = h.IndexOf('/');
        if (slash >= 0) h = h[..slash];
        return h;
    }

    /// <summary>
    /// 通配匹配（ADR-0028 §2.6，与 TLS 通配语义一致）：<c>*.example.com</c> 覆盖 <c>a.example.com</c>
    /// 与 <c>a.b.example.com</c>，**不覆盖** <c>example.com</c>（父域要单独授权）与
    /// <c>evil-example.com</c>（后缀不等价）。比较大小写不敏感。
    /// </summary>
    private static bool HostMatches(string pattern, string host)
    {
        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var suffix = pattern[1..];   // ".example.com"
            return host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(pattern, host, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- 存取 ----------

    /// <summary>读某段的原始 map（保留未识别字段，写回时不丢别人的数据）。</summary>
    private static Dictionary<string, JsonElement> LoadRawSection(string section)
    {
        try
        {
            if (File.Exists(FilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                if (doc.RootElement.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object)
                {
                    var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    foreach (var kv in s.EnumerateObject()) map[kv.Name] = kv.Value.Clone();
                    return map;
                }
            }
        }
        catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Warn("Modules",
                $"[auth] 授权文件损坏，按全部未决处理：{ex.Message}");
        }
        return new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    }

    private static Dictionary<string, JsonElement> LoadSection(string section) => LoadRawSection(section);

    private static void Save(Dictionary<string, JsonElement> modules, Dictionary<string, JsonElement> supersedes,
        Dictionary<string, JsonElement> httpDomains)
    {
        var dir = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath,
            JsonSerializer.Serialize(new { modules, supersedes, httpDomains },
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }
}
