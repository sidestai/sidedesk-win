using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services.Plugins;

/// <summary>
/// HTML 插件私有存储（ADR-0032 S2）：底层迁到 per-plugin .db（PluginDatabaseService，
/// 固定键 <c>html.config</c>，与 sidecar store.* 的裸键空间区分）；get/setConfig 桥形状零变化。
/// 旧 <c>&lt;pluginId&gt;.json</c> 首次读入时一次性导入 .db 后删除（数据不丢、不留双份）。
/// 读写一律经宿主桥，插件不可直接触及其他插件数据。
/// </summary>
internal static class HtmlPluginDataStore
{
    private static readonly object _lock = new();

    /// <summary>HTML 插件整份配置在 .db 中的固定键（与 sidecar store.* 裸键空间区分）。</summary>
    internal const string ConfigKey = "html.config";

    /// <summary>
    /// 数据目录接缝（ADR-0003 模式：必须是属性——ref 程序集剥字段）。
    /// 默认 %LocalAppData%\SideDesk\plugin-data（与 PluginDatabaseService.Dir 同址）；
    /// 端到端测试指到临时目录，避免读写用户真实存档。经显式目录重载传入，不动全局缝隙。
    /// </summary>
    internal static Func<string> DataDirectoryProvider { get; set; } = () => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SideDesk", "plugin-data");

    private static string GetLegacyJsonPath(string pluginId)
    {
        var safe = new string(pluginId.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        if (string.IsNullOrEmpty(safe)) safe = "plugin";
        return Path.Combine(DataDirectoryProvider(), safe + ".json");
    }

    /// <summary>读取插件私有配置（不存在返回空对象；旧 json 首次访问自动导入 .db 并清理）</summary>
    public static JObject Load(string pluginId)
    {
        lock (_lock)
        {
            try
            {
                var dir = DataDirectoryProvider();
                var json = PluginDatabaseService.Get(pluginId, ConfigKey, dir);
                if (json == null)
                {
                    // 一次性迁移（S2）：旧 json 存在 → 导入 .db → 删除旧文件
                    var legacy = GetLegacyJsonPath(pluginId);
                    if (File.Exists(legacy))
                    {
                        json = File.ReadAllText(legacy);
                        PluginDatabaseService.Set(pluginId, ConfigKey, json, dir);
                        TryDeleteLegacy(legacy);
                    }
                }
                return json == null ? new JObject() : JObject.Parse(json);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[HtmlPluginDataStore] load failed ({pluginId}): {ex.Message}");
                return new JObject();
            }
        }
    }

    /// <summary>整体写入插件私有配置（覆盖式；旧 json 若仍存在一并清理——迁移收口）</summary>
    public static void Save(string pluginId, JObject data)
    {
        lock (_lock)
        {
            var dir = DataDirectoryProvider();
            PluginDatabaseService.Set(pluginId, ConfigKey, data.ToString(Formatting.None), dir);
            TryDeleteLegacy(GetLegacyJsonPath(pluginId));
        }
    }

    private static void TryDeleteLegacy(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Framework.RuntimeLog.Warn("PluginLoader", $"[HtmlPluginDataStore] legacy cleanup failed: {ex.Message}"); }
    }

    /// <summary>
    /// 删除插件数据（卸载/删除插件时调用，ADR-0032 卸载删文件语义）。幂等。
    /// 删 .db 由 PluginDatabaseService.DeleteDatabase 承担（PluginAdminSeam.DeletePluginData 统一触达）；
    /// 此处只兜底清理可能残留的旧 json。
    /// </summary>
    public static void DeleteFile(string pluginId)
    {
        lock (_lock)
        {
            TryDeleteLegacy(GetLegacyJsonPath(pluginId));
        }
    }
}
