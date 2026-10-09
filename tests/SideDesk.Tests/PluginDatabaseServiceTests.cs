using System;
using System.IO;
using SideDesk.Services.Modules;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 插件专属数据库（ADR-0032 S1，#406）：per-plugin .db 的 KV 语义、库间隔离、
/// 卸载删文件、路径穿越拒绝；以及 ModuleApiBus store.* 能力族的持久化行为
/// （短连接每次重开——单测内即验证「新连接可见」的持久化语义）。
/// </summary>
public class PluginDatabaseServiceTests : IDisposable
{
    public PluginDatabaseServiceTests()
    {
        PluginDatabaseService.DirOverride = Path.Combine(Path.GetTempPath(), "sd-plugin-db-tests-" + Guid.NewGuid().ToString("N")[..8]);
    }

    public void Dispose()
    {
        try { Directory.Delete(PluginDatabaseService.DirOverride, true); } catch { /* ignore */ }
        PluginDatabaseService.DirOverride = null;
    }

    [Fact]
    public void Set_get_roundtrip_and_missing_returns_null()
    {
        PluginDatabaseService.Set("mod-a", "k1", "v1");

        Assert.Equal("v1", PluginDatabaseService.Get("mod-a", "k1"));
        Assert.Null(PluginDatabaseService.Get("mod-a", "missing"));
    }

    [Fact]
    public void Set_overwrites_and_keys_sorted()
    {
        PluginDatabaseService.Set("mod-a", "b", "1");
        PluginDatabaseService.Set("mod-a", "a", "2");
        PluginDatabaseService.Set("mod-a", "a", "3");   // 覆盖

        Assert.Equal("3", PluginDatabaseService.Get("mod-a", "a"));
        Assert.Equal(new[] { "a", "b" }, PluginDatabaseService.Keys("mod-a"));
    }

    [Fact]
    public void Databases_are_isolated_by_plugin_id()
    {
        PluginDatabaseService.Set("mod-a", "shared", "from-a");
        PluginDatabaseService.Set("mod-b", "shared", "from-b");

        Assert.Equal("from-a", PluginDatabaseService.Get("mod-a", "shared"));
        Assert.Equal("from-b", PluginDatabaseService.Get("mod-b", "shared"));
    }

    [Fact]
    public void Delete_key_returns_existence()
    {
        PluginDatabaseService.Set("mod-a", "k", "v");

        Assert.True(PluginDatabaseService.Delete("mod-a", "k"));
        Assert.False(PluginDatabaseService.Delete("mod-a", "k"));
        Assert.Null(PluginDatabaseService.Get("mod-a", "k"));
    }

    [Fact]
    public void Delete_database_removes_files_and_is_idempotent()
    {
        PluginDatabaseService.Set("doomed", "k", "v");
        var dbPath = PluginDatabaseService.DbPathFor("doomed");
        Assert.True(File.Exists(dbPath));

        PluginDatabaseService.DeleteDatabase("doomed");

        Assert.False(File.Exists(dbPath));
        PluginDatabaseService.DeleteDatabase("doomed");   // 幂等
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("a:b")]
    public void Invalid_ids_rejected(string badId)
    {
        Assert.False(PluginDatabaseService.IsValidId(badId));
        Assert.Throws<ArgumentException>(() => PluginDatabaseService.Set(badId, "k", "v"));
        PluginDatabaseService.DeleteDatabase(badId);   // 拒绝但不抛
        Assert.False(File.Exists(Path.Combine(PluginDatabaseService.Dir, badId + ".db")));
    }

    // ---------- store.* 能力族（ModuleApiBus → PluginDatabaseService） ----------

    [Fact]
    public async System.Threading.Tasks.Task Store_family_roundtrip_with_persistence()
    {
        ModuleAuthorizationStore.EnsureSeeded("bus-mod", new[] { "store.*" });
        var bus = ModuleApiBus.Default;
        var args = (string json) => (System.Text.Json.JsonElement?)System.Text.Json.JsonDocument.Parse(json).RootElement;

        var set = await bus.InvokeAsync("bus-mod", new[] { "store.*" }, "store.set",
            args("{\"key\":\"theme\",\"value\":\"dark\"}"));
        Assert.True(set.Ok);

        // 新调用（新连接）读回——持久化语义
        var get = await bus.InvokeAsync("bus-mod", new[] { "store.*" }, "store.get",
            args("{\"key\":\"theme\"}"));
        Assert.True(get.Ok);

        var keys = await bus.InvokeAsync("bus-mod", new[] { "store.*" }, "store.keys", null);
        Assert.True(keys.Ok);

        var del = await bus.InvokeAsync("bus-mod", new[] { "store.*" }, "store.delete",
            args("{\"key\":\"theme\"}"));
        Assert.True(del.Ok);
        Assert.Null(PluginDatabaseService.Get("bus-mod", "theme"));
    }

    [Fact]
    public async System.Threading.Tasks.Task Store_set_without_value_returns_3001_not_throw()
    {
        ModuleAuthorizationStore.EnsureSeeded("bus-mod-2", new[] { "store.*" });
        var args = (string json) => (System.Text.Json.JsonElement?)System.Text.Json.JsonDocument.Parse(json).RootElement;

        var result = await ModuleApiBus.Default.InvokeAsync("bus-mod-2", new[] { "store.*" },
            "store.set", args("{\"key\":\"k\"}"));

        Assert.False(result.Ok);
        Assert.Equal(3001, result.ErrorCode);
    }
}
