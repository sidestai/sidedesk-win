using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using SideDesk.Framework;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件专属数据库（ADR-0032，#406 S1）：每个插件/模块一个独立 SQLite 文件
/// `<c>%LocalAppData%\SideDesk\plugin-data\<id>.db</c>`——**库即命名空间**：
/// 不用表前缀（跨表撞名不可能）、卸载直接删文件（隔离最干净）、跨插件查询未来经
/// ATTACH DATABASE（只读，WAL 下跨库写事务不做——ADR-0032 预留原则）。
///
/// <para>与 <see cref="LocalDbService"/> / MemoryStoreService 同族：进程级独占资源、
/// 静态类（ADR-0025 的既有例外口径——「与 ModuleApiBus.Default 同性质」）、短连接 + WAL。
/// 核心库 sidedesk.db 与 memory.db 不动。</para>
///
/// <para><b>消费方</b>：sidecar 模块 <c>store.*</c> 能力族（ModuleApiBus，重启持久化）；
/// S2 接入 HTML 插件（json 迁移）与 native 存储。</para>
/// </summary>
public static class PluginDatabaseService
{
    /// <summary>pluginId 合法形态（防路径穿越：无点无斜杠无冒号；比命令总线的 kebab 宽松以兼容存量插件 id）。</summary>
    private static readonly Regex IdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);

    /// <summary>key 上限（防滥用；value 由 SQLite 页自然约束）。</summary>
    private const int MaxKeyLength = 512;

    /// <summary>测试缝隙（ADR-0003 属性形态）：null = %LocalAppData%\SideDesk\plugin-data。</summary>
    internal static string? DirOverride;

    /// <summary>存储根目录。</summary>
    public static string Dir => DirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "plugin-data");

    /// <summary>插件的 .db 路径（不校验 id——内部拼接用；写操作入口才拒非法 id）。</summary>
    public static string DbPathFor(string pluginId) => Path.Combine(Dir, pluginId + ".db");

    /// <summary>校验 pluginId 合法性（非法返回 false，写入口统一拒绝）。</summary>
    public static bool IsValidId(string pluginId) => IdPattern.IsMatch(pluginId);

    /// <summary>写入/更新一个键（value 为字符串；结构化数据由调用方自行 JSON 序列化）。</summary>
    public static void Set(string pluginId, string key, string value)
        => Set(pluginId, key, value, null);

    /// <summary>读一个键；不存在返回 null。</summary>
    public static string? Get(string pluginId, string key)
        => Get(pluginId, key, null);

    /// <summary>列出该插件全部键（按字典序）。</summary>
    public static IReadOnlyList<string> Keys(string pluginId)
        => Keys(pluginId, null);

    /// <summary>删除一个键；键不存在返回 false。</summary>
    public static bool Delete(string pluginId, string key)
        => Delete(pluginId, key, null);

    // ---------- 显式目录重载（internal：HtmlPluginDataStore 沿用自己的 DataDirectoryProvider 缝隙，
    // 不与全局 DirOverride 竞态；S2，ADR-0032） ----------

    internal static void Set(string pluginId, string key, string value, string? dir)
    {
        Validate(pluginId, key);
        using var conn = Open(pluginId, dir);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO plugin_kv(key, value, updated_at) VALUES($k, $v, $t)
            ON CONFLICT(key) DO UPDATE SET value=$v, updated_at=$t
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    internal static string? Get(string pluginId, string key, string? dir)
    {
        Validate(pluginId, key);
        using var conn = Open(pluginId, dir);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM plugin_kv WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    internal static IReadOnlyList<string> Keys(string pluginId, string? dir)
    {
        ValidateId(pluginId);
        var result = new List<string>();
        using var conn = Open(pluginId, dir);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key FROM plugin_kv ORDER BY key";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    internal static bool Delete(string pluginId, string key, string? dir)
    {
        Validate(pluginId, key);
        using var conn = Open(pluginId, dir);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM plugin_kv WHERE key=$k; SELECT changes()";
        cmd.Parameters.AddWithValue("$k", key);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    /// <summary>
    /// 删除整个插件库（卸载/删除插件时调用，ADR-0032 卸载删文件语义）：
    /// 连同 WAL/SHM 副本一并清掉。幂等：文件不存在静默返回。
    /// </summary>
    public static void DeleteDatabase(string pluginId)
    {
        if (!IsValidId(pluginId))
        {
            RuntimeLog.Warn("PluginLoader", $"[plugin-db] 拒绝删除非法 id 的库：{pluginId}");
            return;
        }
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(DbPathFor(pluginId) + suffix); }
            catch (Exception ex) { RuntimeLog.Warn("PluginLoader", $"[plugin-db] 删除 {pluginId}{suffix} 失败：{ex.Message}"); }
        }
        RuntimeLog.Info("PluginLoader", $"[plugin-db] 已删除插件库 {pluginId}.db（卸载清理）");
    }

    private static void Validate(string pluginId, string key)
    {
        ValidateId(pluginId);
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength)
            throw new ArgumentException($"key 非法（空或超 {MaxKeyLength} 字符）");
    }

    private static void ValidateId(string pluginId)
    {
        if (!IsValidId(pluginId))
            throw new ArgumentException($"插件 id 非法（拒路径穿越形态）：{pluginId}");
    }

    /// <summary>打开插件库（建目录/建表/WAL，短连接——仿 LocalDbService.Open；dir 覆盖根目录缝隙）。</summary>
    private static SqliteConnection Open(string pluginId, string? dir = null)
    {
        var root = dir ?? Dir;
        if (!Directory.Exists(root)) Directory.CreateDirectory(root);
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, pluginId + ".db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            // 关池：默认连接池会持有文件句柄，Windows 下卸载删文件会失败（ADR-0032 卸载语义依赖可删）
            Pooling = false,
        }.ToString());
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL;";
            pragma.ExecuteNonQuery();
        }
        using (var schema = conn.CreateCommand())
        {
            schema.CommandText = "CREATE TABLE IF NOT EXISTS plugin_kv(key TEXT PRIMARY KEY, value TEXT NOT NULL, updated_at TEXT NOT NULL)";
            schema.ExecuteNonQuery();
        }
        return conn;
    }
}
