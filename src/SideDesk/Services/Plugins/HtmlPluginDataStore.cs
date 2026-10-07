using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services.Plugins;

/// <summary>
/// HTML 插件私有存储：每个插件一个命名空间文件
/// %LocalAppData%\SideDesk\plugin-data\&lt;pluginId&gt;.json（读写一律经宿主桥，插件不可直接触及其他插件数据）
/// </summary>
internal static class HtmlPluginDataStore
{
    private static readonly object _lock = new();

    /// <summary>
    /// 数据目录接缝（ADR-0003 模式：必须是属性——ref 程序集剥字段）。
    /// 默认 %LocalAppData%\SideDesk\plugin-data；端到端测试指到临时目录，避免读写用户真实存档。
    /// </summary>
    internal static Func<string> DataDirectoryProvider { get; set; } = () => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SideDesk", "plugin-data");

    private static string DataDirectory => DataDirectoryProvider();

    private static string GetFilePath(string pluginId)
    {
        // 文件名清洗，避免插件 id 携带路径字符
        var safe = new string(pluginId.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        if (string.IsNullOrEmpty(safe)) safe = "plugin";
        return Path.Combine(DataDirectory, safe + ".json");
    }

    /// <summary>读取插件私有配置（不存在返回空对象）</summary>
    public static JObject Load(string pluginId)
    {
        lock (_lock)
        {
            try
            {
                var path = GetFilePath(pluginId);
                if (!File.Exists(path)) return new JObject();
                return JObject.Parse(File.ReadAllText(path));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[HtmlPluginDataStore] load failed ({pluginId}): {ex.Message}");
                return new JObject();
            }
        }
    }

    /// <summary>整体写入插件私有配置（覆盖式）</summary>
    public static void Save(string pluginId, JObject data)
    {
        lock (_lock)
        {
            var path = GetFilePath(pluginId);
            Directory.CreateDirectory(DataDirectory);
            File.WriteAllText(path, data.ToString(Formatting.Indented));
        }
    }

    /// <summary>
    /// 删除插件数据文件（卸载/删除插件时调用，ADR-0032 卸载删文件语义）。幂等。
    /// S2 会把 HTML 存储迁到 per-plugin .db（届时本方法与 PluginDatabaseService.DeleteDatabase 合流）。
    /// </summary>
    public static void DeleteFile(string pluginId)
    {
        lock (_lock)
        {
            try
            {
                var path = GetFilePath(pluginId);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("PluginLoader", $"[HtmlPluginDataStore] delete failed ({pluginId}): {ex.Message}");
            }
        }
    }
}
