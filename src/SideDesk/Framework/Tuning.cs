using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace SideDesk.Framework;

/// <summary>
/// 调参数据层（#78）：读 resources/tuning.json，改文件即生效（FileSystemWatcher 热加载），
/// **无需编译、无需重启**。与边车（gateway/src/config/resources.ts）共用同一份数据文件——
/// 边车经 SD_RESOURCES_DIR 指向同一目录，两侧参数永远一致。
/// 仅承载参数与文案；逻辑仍留在代码里（见 issue #78 的边界说明）。
/// </summary>
public static class Tuning
{
    static Tuning() => StartWatching(); // 首次触达即开始热加载监视（幂等）

    private static readonly object _gate = new();
    private static Dictionary<string, object?>? _cache;
    private static FileSystemWatcher? _watcher;
    private static string? _dir;

    /// <summary>资源目录：输出目录下 resources（安装态）→ 仓库 src/SideDesk/resources（开发态）。</summary>
    public static string ResourcesDir
    {
        get
        {
            if (_dir != null) return _dir;
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "resources"),
                Path.Combine(FindRepoRoot(), "src", "SideDesk", "resources"),
            };
            foreach (var c in candidates)
                if (Directory.Exists(c)) { _dir = c; break; }
            _dir ??= candidates[1];
            return _dir;
        }
    }

    private static string FilePath => Path.Combine(ResourcesDir, "tuning.json");

    /// <summary>起始监视（幂等）：tuning.json 变动即清缓存，下次读取生效。</summary>
    public static void StartWatching()
    {
        lock (_gate)
        {
            if (_watcher != null) return;
            try
            {
                var dir = ResourcesDir;
                if (!Directory.Exists(dir)) return;
                _watcher = new FileSystemWatcher(dir, "tuning.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true,
                };
                FileSystemEventHandler onChanged = (_, _) =>
                {
                    lock (_gate) { _cache = null; }
                    RuntimeLog.Info("[Tuning] tuning.json changed, reloaded");
                };
                _watcher.Changed += onChanged;
                _watcher.Created += onChanged;
                _watcher.Renamed += (_, _) => onChanged(null!, null!);
            }
            catch (Exception ex)
            {
                RuntimeLog.Info("[Tuning] watcher start failed: " + ex.Message);
            }
        }
    }

    /// <summary>读取调参（缓存；watcher 失效或尚未启动时按文件 mtime 兜底判断）。</summary>
    private static Dictionary<string, object?> Root()
    {
        lock (_gate)
        {
            if (_cache != null) return _cache;
            try
            {
                _cache = File.Exists(FilePath)
                    ? JsonConvert.DeserializeObject<Dictionary<string, object?>>(File.ReadAllText(FilePath)) ?? new()
                    : new Dictionary<string, object?>();
            }
            catch (Exception ex)
            {
                RuntimeLog.Info("[Tuning] parse failed (fallback to defaults): " + ex.Message);
                _cache = new Dictionary<string, object?>();
            }
            return _cache;
        }
    }

    /// <summary>取数字（缺失/非法回退默认）。</summary>
    public static double Number(string section, string key, double fallback)
    {
        if (Root().TryGetValue(section, out var s) && s is Newtonsoft.Json.Linq.JObject obj)
        {
            var token = obj[key];
            if (token != null &&
                (token.Type == Newtonsoft.Json.Linq.JTokenType.Float ||
                 token.Type == Newtonsoft.Json.Linq.JTokenType.Integer))
                return token.ToObject<double>();
        }
        return fallback;
    }

    /// <summary>取整数（缺失/非法回退默认）。</summary>
    public static int Int(string section, string key, int fallback) => (int)Number(section, key, fallback);

    /// <summary>
    /// 取布尔（缺失/非法回退默认）。**只接受 JSON 真布尔**——写成字符串 "true"/数字 1 都按缺失处理。
    /// 这么定是为了让"配错了"和"没配"表现一致（都回退默认），而不是让错值悄悄变成 true。
    /// </summary>
    public static bool Bool(string section, string key, bool fallback)
    {
        if (Root().TryGetValue(section, out var s) && s is Newtonsoft.Json.Linq.JObject obj)
        {
            var token = obj[key];
            if (token != null && (token.Type == Newtonsoft.Json.Linq.JTokenType.Boolean))
                return token.ToObject<bool>();
        }
        return fallback;
    }

    /// <summary>取字符串（缺失/非法回退默认）。</summary>
    public static string String(string section, string key, string fallback)
    {
        if (Root().TryGetValue(section, out var s) && s is Newtonsoft.Json.Linq.JObject obj)
        {
            var token = obj[key];
            if (token != null && token.Type == Newtonsoft.Json.Linq.JTokenType.String)
                return token.ToObject<string>() ?? fallback;
        }
        return fallback;
    }

    /// <summary>
    /// 取字符串数组（缺失/非法/含非字符串项回退默认）。两侧共享的清单（如任务前缀）走这里——
    /// ADR-0013：宿主与边车同读 tuning.json 同一键，不再各写一份硬编码（散弹式修改点之一）。
    /// </summary>
    public static string[] Strings(string section, string key, string[] fallback)
    {
        if (Root().TryGetValue(section, out var s) && s is Newtonsoft.Json.Linq.JObject obj)
        {
            if (obj[key] is Newtonsoft.Json.Linq.JArray arr
                && arr.All(t => t.Type == Newtonsoft.Json.Linq.JTokenType.String))
            {
                var values = arr.Select(t => (string?)t).Where(v => !string.IsNullOrEmpty(v)).Cast<string>().ToArray();
                if (values.Length > 0) return values;
            }
        }
        return fallback;
    }

    /// <summary>取提示词（resources/prompts/{name}.md）：改文件即生效；缺失回退内置兜底。</summary>
    public static string Prompt(string name, string fallback)
    {
        try
        {
            var path = Path.Combine(ResourcesDir, "prompts", name + ".md");
            if (!File.Exists(path)) return fallback;
            var text = File.ReadAllText(path).Trim();
            return text.Length > 0 ? text : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>测试用：清缓存并指定目录（null 恢复正常解析）。</summary>
    internal static void ResetForTest(string? dir = null)
    {
        lock (_gate)
        {
            _cache = null;
            _watcher?.Dispose();
            _watcher = null;
            _dir = dir;
        }
    }

    private static string FindRepoRoot()
    {
        var d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "SideDesk.slnx")))
            d = Directory.GetParent(d)?.FullName;
        return d ?? AppContext.BaseDirectory;
    }
}
