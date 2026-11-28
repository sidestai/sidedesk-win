using System;
using System.IO;
using Newtonsoft.Json.Linq;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 存储隔离 S2（ADR-0032，#414）：HTML json→.db 一次性迁移、桥形状不变、
/// 键空间区分（html.config vs sidecar 裸键）、native IPluginStorage 锁死 id。
/// </summary>
public class PluginStorageMigrationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly Func<string> _originalProvider;

    public PluginStorageMigrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "sd-storage-s2-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _originalProvider = HtmlPluginDataStore.DataDirectoryProvider;
        HtmlPluginDataStore.DataDirectoryProvider = () => _tempDir;
    }

    public void Dispose()
    {
        HtmlPluginDataStore.DataDirectoryProvider = _originalProvider;
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    private string LegacyJsonPath(string id) => Path.Combine(_tempDir, id + ".json");

    [Fact]
    public void Legacy_json_migrates_on_first_load_then_removed()
    {
        var legacy = new JObject { ["score"] = 99, ["name"] = "old-save" };
        File.WriteAllText(LegacyJsonPath("migr-mod"), legacy.ToString());

        var loaded = HtmlPluginDataStore.Load("migr-mod");

        Assert.Equal(99, (int)loaded["score"]);
        Assert.False(File.Exists(LegacyJsonPath("migr-mod")), "旧 json 应在导入后被清理");

        // 二次读：数据已在 .db（json 已删仍能读回）
        Assert.Equal("old-save", (string?)HtmlPluginDataStore.Load("migr-mod")["name"]);
    }

    [Fact]
    public void Save_overrides_and_cleans_legacy()
    {
        File.WriteAllText(LegacyJsonPath("over-mod"), new JObject { ["stale"] = true }.ToString());

        HtmlPluginDataStore.Save("over-mod", new JObject { ["fresh"] = "yes" });

        Assert.Equal("yes", (string?)HtmlPluginDataStore.Load("over-mod")["fresh"]);
        Assert.Null(HtmlPluginDataStore.Load("over-mod")["stale"]);
        Assert.False(File.Exists(LegacyJsonPath("over-mod")));
    }

    [Fact]
    public void Fresh_plugin_starts_empty()
    {
        var loaded = HtmlPluginDataStore.Load("brand-new-mod");
        Assert.Empty(loaded);
    }

    [Fact]
    public void Html_config_and_module_store_share_db_but_not_keyspace()
    {
        // HTML 整份配置（html.config 键）与 sidecar store.*（裸键）同一 .db 文件、互不干扰
        HtmlPluginDataStore.Save("dual-mod", new JObject { ["theme"] = "dark" });
        Services.Plugins.PluginDatabaseService.Set("dual-mod", "counter", "42", _tempDir);

        Assert.Equal("dark", (string?)HtmlPluginDataStore.Load("dual-mod")["theme"]);
        Assert.Equal("42", Services.Plugins.PluginDatabaseService.Get("dual-mod", "counter", _tempDir));
        Assert.DoesNotContain("theme", Services.Plugins.PluginDatabaseService.Keys("dual-mod", _tempDir));
    }

    [Fact]
    public void Native_storage_roundtrip_and_id_locked()
    {
        var storage = new PluginStorage("native-mod");
        Assert.Equal("native-mod", storage.PluginId);

        storage.Set("k", "v");
        Assert.Equal("v", storage.Get("k"));
        Assert.Equal(new[] { "k" }, storage.Keys());
        Assert.True(storage.Delete("k"));
        Assert.Null(storage.Get("k"));

        // 库即命名空间：与另一插件的同键互不可见（句柄锁死 id，无法指向他人）
        var other = new PluginStorage("native-other");
        other.Set("k", "from-other");
        Assert.Null(storage.Get("k"));
    }

    [Fact]
    public void DeleteFile_cleans_legacy_json_only()
    {
        File.WriteAllText(LegacyJsonPath("gone-mod"), "{}");
        HtmlPluginDataStore.DeleteFile("gone-mod");
        Assert.False(File.Exists(LegacyJsonPath("gone-mod")));
        HtmlPluginDataStore.DeleteFile("gone-mod");   // 幂等
    }
}
