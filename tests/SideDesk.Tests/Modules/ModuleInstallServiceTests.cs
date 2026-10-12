using System;
using System.IO;
using System.IO.Compression;
using SideDesk.Models;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// 第三方模块安装链路单测（#657 批 1）：清单扫描 + zip 导入/卸载 + 授权记账的联动。
/// 每个用例自建临时目录（经 <see cref="ModuleCatalog.DirOverride"/> 缝隙），不碰真实 LocalAppData。
/// </summary>
public sealed class ModuleInstallServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sidek-mod-test-" + Guid.NewGuid().ToString("N"));
    private readonly string? _prevCatalogOverride = ModuleCatalog.DirOverride;
    private readonly string? _prevAuthOverride = ModuleAuthorizationStore.DirOverride;

    public ModuleInstallServiceTests()
    {
        Directory.CreateDirectory(_root);
        ModuleCatalog.DirOverride = Path.Combine(_root, "modules");
        ModuleAuthorizationStore.DirOverride = _root;   // 授权记账同样落临时目录，别碰真实 LocalAppData
    }

    public void Dispose()
    {
        ModuleCatalog.DirOverride = _prevCatalogOverride;
        ModuleAuthorizationStore.DirOverride = _prevAuthOverride;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { /* 清理失败不致命 */ }
    }

    /// <summary>造一个最小可装模块包：module.json + 假 entry 文件。</summary>
    private string MakeZip(string id = "demo", string? entry = "demo.exe", string? manifestOverride = null)
    {
        var staging = Path.Combine(_root, "stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var manifest = manifestOverride ?? $"{{\"id\":\"{id}\",\"name\":\"{id}\",\"version\":\"1.2.3\",\"entry\":\"{entry}\"}}";
        File.WriteAllText(Path.Combine(staging, "module.json"), manifest);
        if (entry != null) File.WriteAllText(Path.Combine(staging, entry), "fake");
        var zip = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    [Fact]
    public void 导入_合法包_装到模块目录并读回清单()
    {
        var svc = new ModuleInstallService();
        var r = svc.Import(MakeZip());

        Assert.True(r.Ok);
        Assert.Equal("demo", r.Manifest!.Id);
        Assert.Equal("1.2.3", r.Manifest.Version);
        Assert.True(File.Exists(Path.Combine(ModuleCatalog.ModulesDir, "demo", "demo.exe")));

        var scanned = new ModuleCatalog().Scan();
        Assert.Single(scanned);
        Assert.Equal("demo", scanned[0].Id);
    }

    [Fact]
    public void 导入_缺清单_拒绝且不落盘()
    {
        var staging = Path.Combine(_root, "noManifest");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "readme.txt"), "x");
        var zip = Path.Combine(_root, "noManifest.zip");
        ZipFile.CreateFromDirectory(staging, zip);

        var r = new ModuleInstallService().Import(zip);

        Assert.False(r.Ok);
        Assert.Equal("modules.import.noManifest", r.ErrorKey);
        Assert.False(Directory.Exists(ModuleCatalog.ModulesDir));
    }

    [Fact]
    public void 导入_entry缺失_拒绝()
    {
        // 清单声明了一个包里**没有**的 entry（entry:null = 不写该文件，清单里仍声明它）
        var r = new ModuleInstallService().Import(MakeZip(entry: null,
            manifestOverride: "{\"id\":\"demo\",\"name\":\"demo\",\"version\":\"1.0.0\",\"entry\":\"missing.exe\"}"));

        Assert.False(r.Ok);
        Assert.Equal("modules.import.entryMissing", r.ErrorKey);
    }

    [Fact]
    public void 导入_清单缺entry字段_拒绝()
    {
        var r = new ModuleInstallService().Import(
            MakeZip(manifestOverride: "{\"id\":\"demo\",\"name\":\"demo\",\"version\":\"1.0.0\"}"));

        Assert.False(r.Ok);
        Assert.Equal("modules.import.noEntry", r.ErrorKey);
    }

    [Fact]
    public void 卸载_删目录并抹除授权记账()
    {
        var svc = new ModuleInstallService();
        Assert.True(svc.Import(MakeZip()).Ok);

        ModuleAuthorizationStore.Set("demo", ModuleAuthorizationStore.ModuleGrant.Denied, Array.Empty<string>());
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Denied, ModuleAuthorizationStore.StatusOf("demo"));

        Assert.True(svc.Uninstall("demo"));

        Assert.False(Directory.Exists(Path.Combine(ModuleCatalog.ModulesDir, "demo")));
        // 卸载即清账：重装不会继承旧授权
        Assert.Equal(ModuleAuthorizationStore.Undecided, ModuleAuthorizationStore.StatusOf("demo"));
    }

    [Fact]
    public void 覆盖安装_清掉旧授权记账()
    {
        var svc = new ModuleInstallService();
        Assert.True(svc.Import(MakeZip()).Ok);
        ModuleAuthorizationStore.Set("demo", ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "demo.*" });
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted, ModuleAuthorizationStore.StatusOf("demo"));

        Assert.True(svc.Import(MakeZip()).Ok);

        // 换了代码就得重新授权：覆盖安装（同 id 重装/升级）不继承旧授权
        Assert.Equal(ModuleAuthorizationStore.Undecided, ModuleAuthorizationStore.StatusOf("demo"));
    }

    [Fact]
    public void 扫描_坏清单跳过_好清单仍在()
    {
        var svc = new ModuleInstallService();
        Assert.True(svc.Import(MakeZip("good")).Ok);

        var broken = Path.Combine(ModuleCatalog.ModulesDir, "broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, "module.json"), "{ not json");

        var scanned = new ModuleCatalog().Scan();

        Assert.Single(scanned);
        Assert.Equal("good", scanned[0].Id);
    }
}
