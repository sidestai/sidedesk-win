using System;
using System.IO;
using Newtonsoft.Json;
using SideDesk.Models;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// kind 运行时形态（#767）的纯逻辑单测：白名单解析、清单反序列化（含缺省与未知值回落）、
/// ModuleCatalog 双文件名兼容（module.json 优先、plugin.json 回落 + kind 推断 + permissions 映射）。
/// </summary>
public sealed class ModuleManifestKindTests : IDisposable
{
    private readonly string _tmpDir;
    private readonly string? _savedOverride;

    public ModuleManifestKindTests()
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), "sd-kind-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tmpDir);
        _savedOverride = ModuleCatalog.DirOverride;
        ModuleCatalog.DirOverride = _tmpDir;
    }

    public void Dispose()
    {
        ModuleCatalog.DirOverride = _savedOverride;
        try { Directory.Delete(_tmpDir, recursive: true); } catch { /* 临时目录，删不掉不阻断 */ }
    }

    // ---------- 白名单解析 ----------

    [Theory]
    [InlineData("exe", ModuleKind.Exe)]
    [InlineData("dll", ModuleKind.Dll)]
    [InlineData("html", ModuleKind.Html)]
    public void 解析_白名单三值_逐一命中(string raw, ModuleKind expected)
    {
        Assert.True(ModuleKinds.TryParse(raw, out var kind));
        Assert.Equal(expected, kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Exe")]        // 大小写敏感（与门禁同判据）
    [InlineData("widget")]
    [InlineData("exe ")]
    public void 解析_白名单外或形态非法_返回false(string? raw)
    {
        Assert.False(ModuleKinds.TryParse(raw, out _));
    }

    [Theory]
    [InlineData(ModuleKind.Exe, "exe")]
    [InlineData(ModuleKind.Dll, "dll")]
    [InlineData(ModuleKind.Html, "html")]
    public void 逆向表_枚举转清单字符串(ModuleKind kind, string token)
    {
        Assert.Equal(token, ModuleKinds.ToToken(kind));
    }

    // ---------- kind 推断（兼容读取的核心规则） ----------

    [Fact]
    public void 推断_mode为html_命中html()
    {
        Assert.Equal(ModuleKind.Html, ModuleKinds.Infer("html", null));
        Assert.Equal(ModuleKind.Html, ModuleKinds.Infer("html", "anything.dll"));   // mode 优先
    }

    [Fact]
    public void 推断_entry后缀dll_命中dll()
    {
        Assert.Equal(ModuleKind.Dll, ModuleKinds.Infer(null, "SystemCleaner.dll"));
        Assert.Equal(ModuleKind.Dll, ModuleKinds.Infer(null, "a.DLL"));   // 大小写不敏感
    }

    [Fact]
    public void 推断_都缺_回落exe()
    {
        Assert.Equal(ModuleKind.Exe, ModuleKinds.Infer(null, null));
        Assert.Equal(ModuleKind.Exe, ModuleKinds.Infer(null, ""));
        Assert.Equal(ModuleKind.Exe, ModuleKinds.Infer(null, "app.exe"));
    }

    // ---------- 清单反序列化 ----------

    [Fact]
    public void 清单_有kind_按声明解析()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>(
            """{"id":"demo","kind":"dll","entry":"demo.dll","typeName":"Demo.Plugin"}""")!;
        Assert.Equal(ModuleKind.Dll, m.Kind);
        Assert.Equal("demo.dll", m.Entry);
        Assert.Equal("Demo.Plugin", m.TypeName);
    }

    [Fact]
    public void 清单_缺kind字段_回落exe_向后兼容()
    {
        // 现有 module.json 一字不改也能跑（#767 缺省语义）
        var m = JsonConvert.DeserializeObject<ModuleManifest>(
            """{"id":"demo","entry":"demo.exe"}""")!;
        Assert.Equal(ModuleKind.Exe, m.Kind);
        Assert.Null(m.KindRaw);
    }

    [Fact]
    public void 清单_未知kind_回落exe_不炸(  )
    {
        // 宽松解析：坏一个字段不废整份清单
        var m = JsonConvert.DeserializeObject<ModuleManifest>(
            """{"id":"demo","kind":"widget","entry":"demo.exe"}""")!;
        Assert.Equal(ModuleKind.Exe, m.Kind);
        Assert.Equal("widget", m.KindRaw);   // 原字符串保留以便日志
    }

    [Fact]
    public void 清单_html字段_按需解析()
    {
        var m = JsonConvert.DeserializeObject<ModuleManifest>(
            """{"id":"demo","kind":"html","moduleHtml":"index.html","settingsHtml":"settings.html"}""")!;
        Assert.Equal(ModuleKind.Html, m.Kind);
        Assert.Equal("index.html", m.ModuleHtml);
        Assert.Equal("settings.html", m.SettingsHtml);
    }

    // ---------- Catalog 双文件名兼容 ----------

    [Fact]
    public void Catalog_同目录两个清单_module优先()
    {
        var dir = Path.Combine(_tmpDir, "both");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "module.json"), """{"id":"both","kind":"exe","entry":"new.exe"}""");
        File.WriteAllText(Path.Combine(dir, "plugin.json"), """{"id":"both","entry":"old.dll"}""");

        var m = ModuleCatalog.ReadManifest(dir);

        Assert.NotNull(m);
        Assert.Equal(ModuleKind.Exe, m!.Kind);
        Assert.Equal("new.exe", m.Entry);
    }

    [Fact]
    public void Catalog_只有plugin_json_回落读取并推断kind()
    {
        var dir = Path.Combine(_tmpDir, "legacy-dll");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"),
            """{"id":"legacy-dll","name":"Legacy","entry":"Legacy.dll"}""");

        var m = ModuleCatalog.ReadManifest(dir);

        Assert.NotNull(m);
        Assert.Equal(ModuleKind.Dll, m!.Kind);   // .dll 后缀推断
        Assert.Equal("Legacy.dll", m.Entry);
    }

    [Fact]
    public void Catalog_plugin_json含mode_html_推断html()
    {
        var dir = Path.Combine(_tmpDir, "legacy-html");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"),
            """{"id":"legacy-html","mode":"html","moduleHtml":"index.html"}""");

        var m = ModuleCatalog.ReadManifest(dir);

        Assert.NotNull(m);
        Assert.Equal(ModuleKind.Html, m!.Kind);
        Assert.Equal("index.html", m.ModuleHtml);
    }

    [Fact]
    public void Catalog_plugin_json的permissions_映射到capabilities()
    {
        var dir = Path.Combine(_tmpDir, "legacy-perms");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"),
            """{"id":"legacy-perms","entry":"a.dll","permissions":["log.write","config.read"]}""");

        var m = ModuleCatalog.ReadManifest(dir);

        Assert.NotNull(m);
        Assert.Equal(new[] { "log.write", "config.read" }, m!.Capabilities);
    }

    [Fact]
    public void Catalog_plugin_json同时有capabilities和permissions_前者优先()
    {
        // 显式字段永远优先——兼容映射只在缺失时兜底
        var dir = Path.Combine(_tmpDir, "legacy-both-perms");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"),
            """{"id":"x","entry":"a.dll","capabilities":["store.read"],"permissions":["log.write"]}""");

        var m = ModuleCatalog.ReadManifest(dir);

        Assert.NotNull(m);
        Assert.Equal(new[] { "store.read" }, m!.Capabilities);
    }

    [Fact]
    public void Catalog_plugin_json显式kind字段_推断不覆盖()
    {
        // 老清单也可以显式写 kind（迁移中间态）——显式永远优先
        var dir = Path.Combine(_tmpDir, "legacy-explicit");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"),
            """{"id":"x","kind":"exe","entry":"a.dll"}""");

        var m = ModuleCatalog.ReadManifest(dir);

        Assert.NotNull(m);
        Assert.Equal(ModuleKind.Exe, m!.Kind);   // 显式 exe 压过 .dll 后缀推断
    }

    [Fact]
    public void Catalog_两个都缺_返回null()
    {
        var dir = Path.Combine(_tmpDir, "empty");
        Directory.CreateDirectory(dir);

        Assert.Null(ModuleCatalog.ReadManifest(dir));
    }
}
