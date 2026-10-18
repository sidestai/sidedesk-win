using System.IO;
using System.Text.Json;

namespace SideDesk.Framework;

/// <summary>
/// 运行时配置层（issue #39，配置与代码解耦）：服务端口等运行参数从代码硬编码抽到集中配置。
///
/// 读取优先级：环境变量 SIDESK_&lt;KEY&gt;（. → _，如 SIDESK_WS_PORT）&gt; runtime-config.json（exe 旁）&gt; 代码默认值。
/// - 文件不存在时启动会写一份当前全量默认模板（自文档化，用户可直接改）
/// - 文件缺失的键回落代码默认（升级新增键无需迁移旧文件）
/// - 与 Settings（用户级 UI 配置）分层：本层面向高级用户/运维（端口冲突自救），无 UI
/// </summary>
public static class RuntimeConfig
{
    /// <summary>测试缝隙：覆盖配置目录（null = exe 旁，ADR-0003 同款模式）</summary>
    internal static string? DirOverride;

    private static string ConfigPath => Path.Combine(DirOverride ?? AppContext.BaseDirectory, "runtime-config.json");

    private static readonly object _lock = new();
    private static Dictionary<string, JsonElement>? _cache;

    private static Dictionary<string, JsonElement> Load()
    {
        if (_cache != null) return _cache;
        lock (_lock)
        {
            if (_cache != null) return _cache;
            var dict = new Dictionary<string, JsonElement>();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
                    foreach (var p in doc.RootElement.EnumerateObject())
                        dict[p.Name] = p.Value.Clone();
                }
            }
            catch { /* 配置文件损坏 → 全量回落代码默认（不阻断启动），下次写模板时被修复 */ }
            _cache = dict;
            return dict;
        }
    }

    /// <summary>读整数配置：环境变量 SIDESK_WS_PORT &gt; 文件 ws.port &gt; 默认值</summary>
    public static int GetInt(string key, int defaultValue)
    {
        var env = Environment.GetEnvironmentVariable(EnvName(key));
        if (int.TryParse(env, out var envVal)) return envVal;
        if (Load().TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v))
            return v;
        return defaultValue;
    }

    /// <summary>读字符串配置（同优先级）</summary>
    public static string GetString(string key, string defaultValue)
    {
        var env = Environment.GetEnvironmentVariable(EnvName(key));
        if (!string.IsNullOrEmpty(env)) return env;
        if (Load().TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? defaultValue;
        return defaultValue;
    }

    /// <summary>读布尔配置（同优先级；环境变量 1/true/yes 大小写不敏感）</summary>
    public static bool GetBool(string key, bool defaultValue)
    {
        var env = Environment.GetEnvironmentVariable(EnvName(key));
        if (bool.TryParse(env, out var envVal)) return envVal;
        if (Load().TryGetValue(key, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return el.GetBoolean();
        return defaultValue;
    }

    /// <summary>当前全量默认键值（写模板用）：新增配置项在此登记——单一事实源</summary>
    internal static Dictionary<string, object> AllDefaults() => new()
    {
        ["ws.port"] = WebSocketPortDefault,
        ["mcp.port"] = McpPortDefault,
        ["bus.port"] = BusPortDefault,
    };

    /// <summary>写默认模板（exe 旁无文件时启动调用；已存在不覆盖——用户改动优先）</summary>
    public static void WriteTemplateIfMissing()
    {
        try
        {
            if (File.Exists(ConfigPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(AllDefaults(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* 无写权限（Program Files 等）→ 静默，配置仍可用代码默认 */ }
    }

    /// <summary>重置缓存（测试缝隙：换 DirOverride 后强制重读）</summary>
    internal static void ResetCacheForTests()
    {
        lock (_lock) { _cache = null; }
    }

    // 代码默认值（原各服务硬编码，迁入后服务不再持有常量）
    public const int WebSocketPortDefault = 19191;
    public const int McpPortDefault = 19192;
    /// <summary>命令总线 HTTP 端点默认端口（ADR-0031 P3，#399）。</summary>
    public const int BusPortDefault = 19193;

    private static string EnvName(string key) => "SIDESK_" + key.ToUpperInvariant().Replace('.', '_');
}
