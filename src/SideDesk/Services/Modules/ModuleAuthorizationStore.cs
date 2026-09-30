using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块授权存储（ADR-0019 §2 第一时刻「安装期授权」的持久化层，#163）：
/// <c>%LocalAppData%\SideDesk\module-authorizations.json</c>，机器级用户决定——**不进云同步**。
///
/// <para>v1 语义（诚实标注）：随包官方模块（pomodoro）**缺省视为已授权**（ADR-0019 §6
/// 「v1 只支持可信模块」）；安装 UI 落地后，第三方模块缺省 = undecided = 运行时恒拒。
/// 拒绝粒度 v1 = 整模块（denied 状态），拒绝后的调用一律 capability_not_granted + 审计。</para>
///
/// <para>授权的不是「模块能不能跑」，而是它声明的能力族——运行时按族逐方法检查
/// （ModuleApiBus 调用时刻）。</para>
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

    private static readonly object _lock = new();

    /// <summary>读取模块授权（无记录 → null；调用方决定缺省语义——官方模块 = 视为已授权）。</summary>
    public static ModuleGrant? Get(string moduleId)
    {
        lock (_lock)
        {
            foreach (var kv in Load().EnumerateObject())
                if (kv.Name == moduleId)
                {
                    var o = kv.Value;
                    var status = o.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
                    var families = new List<string>();
                    if (o.TryGetProperty("grantedFamilies", out var gf) && gf.ValueKind == JsonValueKind.Array)
                        foreach (var f in gf.EnumerateArray())
                            if (f.GetString() is { } g) families.Add(g);
                    var at = o.TryGetProperty("decidedAt", out var da) ? da.GetString() ?? "" : "";
                    return new ModuleGrant(status, families, at);
                }
            return null;
        }
    }

    /// <summary>写授权决定（安装/设置页调用）。</summary>
    public static void Set(string moduleId, string status, IReadOnlyList<string> grantedFamilies)
    {
        lock (_lock)
        {
            var root = Load();
            var entry = new
            {
                status,
                grantedFamilies,
                decidedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            };
            var map = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in root.EnumerateObject())
                map[kv.Name] = JsonSerializer.Deserialize<JsonElement>(kv.Value.GetRawText());
            map[moduleId] = entry;

            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(new { modules = map },
                    new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
    }

    /// <summary>
    /// 官方随包模块的授权种子（v1 trust 口径，ADR-0019 §6）：无记录即授予其声明的能力族。
    /// 安装 UI 落地后，第三方模块缺省 = undecided = 运行时恒拒（fail-closed）。
    /// </summary>
    public static void EnsureSeeded(string moduleId, IReadOnlyList<string> grantedFamilies)
    {
        if (Get(moduleId) != null) return;
        Set(moduleId, ModuleGrant.Granted, grantedFamilies);
    }

    private static JsonElement Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                // 条目在 modules 子对象下；Clone 脱离 document 生命周期
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                return doc.RootElement.TryGetProperty("modules", out var m)
                    ? m.Clone()
                    : JsonDocument.Parse("{}").RootElement.Clone();
            }
        }
        catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Warn("Modules",
                $"[auth] 授权文件损坏，按全部未决处理：{ex.Message}");
        }
        return JsonDocument.Parse("{}").RootElement.Clone();
    }
}
