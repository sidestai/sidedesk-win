using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// 「导入/卸载**不破坏既有状态**」验收（#657）。
///
/// <para>形态抄自 REA（morluto/rea）的 acceptance 用例：一条用例走完
/// 安装 → 重复安装（幂等）→ 卸载（回原状），并在**每一步**断言调用方已有的东西没被动——
/// 既有模块的目录、其它模块的授权条目。</para>
///
/// <para>钉的是"不破坏"而不是"能装上"：能装上早被 <see cref="ModuleInstallServiceTests"/> 覆盖了，
/// 这里防的是"装一个模块顺手把别人的东西洗了"这类回归。</para>
/// </summary>
public sealed class ModuleInstallNonDestructiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sidek-mod-nd-" + Guid.NewGuid().ToString("N"));
    private readonly string? _prevCatalog = ModuleCatalog.DirOverride;
    private readonly string? _prevAuth = ModuleAuthorizationStore.DirOverride;

    public ModuleInstallNonDestructiveTests()
    {
        Directory.CreateDirectory(_root);
        ModuleCatalog.DirOverride = Path.Combine(_root, "modules");
        ModuleAuthorizationStore.DirOverride = _root;
    }

    public void Dispose()
    {
        ModuleCatalog.DirOverride = _prevCatalog;
        ModuleAuthorizationStore.DirOverride = _prevAuth;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { /* 清理失败不致命 */ }
    }

    private string MakeZip(string id, string payload = "fake")
    {
        var staging = Path.Combine(_root, "stage-" + id + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "module.json"),
            $"{{\"id\":\"{id}\",\"name\":\"{id}\",\"version\":\"1.0.0\",\"entry\":\"{id}.exe\"}}");
        File.WriteAllText(Path.Combine(staging, id + ".exe"), payload);
        var zip = Path.Combine(_root, id + "-" + Guid.NewGuid().ToString("N") + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    private string EntryPath(string id) => Path.Combine(ModuleCatalog.ModulesDir, id, id + ".exe");

    [Fact]
    public void 装新模块_不动既有模块的目录与授权()
    {
        var svc = new ModuleInstallService();
        Assert.True(svc.Import(MakeZip("alpha", "alpha-payload")).Ok);

        ModuleAuthorizationStore.Set("alpha", ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "alpha.*" });
        ModuleAuthorizationStore.Set("beta", ModuleAuthorizationStore.ModuleGrant.Denied, new[] { "beta.*" });

        var alphaBytes = File.ReadAllBytes(EntryPath("alpha"));

        Assert.True(svc.Import(MakeZip("gamma", "gamma-payload")).Ok);

        // 既有模块的产物与授权**原样**
        Assert.Equal(alphaBytes, File.ReadAllBytes(EntryPath("alpha")));
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted, ModuleAuthorizationStore.Get("alpha")!.Status);
        Assert.Equal(new[] { "alpha.*" }, ModuleAuthorizationStore.Get("alpha")!.GrantedFamilies);
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Denied, ModuleAuthorizationStore.Get("beta")!.Status);
        Assert.Equal(new[] { "beta.*" }, ModuleAuthorizationStore.Get("beta")!.GrantedFamilies);
    }

    [Fact]
    public void 重复导入同一模块_内容幂等()
    {
        var svc = new ModuleInstallService();
        Assert.True(svc.Import(MakeZip("alpha", "payload-1")).Ok);
        var first = File.ReadAllBytes(EntryPath("alpha"));

        Assert.True(svc.Import(MakeZip("alpha", "payload-1")).Ok);

        // 同包再装一次：产物逐字节一致（覆盖安装是替换，不是叠加）
        Assert.Equal(first, File.ReadAllBytes(EntryPath("alpha")));
        Assert.Single(new ModuleCatalog().Scan());
    }

    [Fact]
    public void 卸载_回到装它之前的状态()
    {
        var svc = new ModuleInstallService();
        Assert.True(svc.Import(MakeZip("alpha", "alpha-payload")).Ok);
        ModuleAuthorizationStore.Set("alpha", ModuleAuthorizationStore.ModuleGrant.Granted, new[] { "alpha.*" });
        ModuleAuthorizationStore.Set("beta", ModuleAuthorizationStore.ModuleGrant.Denied, new[] { "beta.*" });

        var before = new ModuleCatalog().Scan().Select(m => m.Id).ToArray();
        Assert.True(svc.Import(MakeZip("gamma")).Ok);
        Assert.True(svc.Uninstall("gamma"));

        // 卸载只带走自己的东西：目录没了，别人的授权条目一个不动
        Assert.False(Directory.Exists(Path.Combine(ModuleCatalog.ModulesDir, "gamma")));
        Assert.Equal(before, new ModuleCatalog().Scan().Select(m => m.Id).ToArray());
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted, ModuleAuthorizationStore.Get("alpha")!.Status);
        Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Denied, ModuleAuthorizationStore.Get("beta")!.Status);
    }

    [Fact]
    public void 导入失败_不留下半个模块()
    {
        var svc = new ModuleInstallService();

        // 清单声明了包里没有的 entry → 导入失败
        var staging = Path.Combine(_root, "broken");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "module.json"),
            "{\"id\":\"broken\",\"name\":\"broken\",\"version\":\"1.0.0\",\"entry\":\"nope.exe\"}");
        var zip = Path.Combine(_root, "broken.zip");
        ZipFile.CreateFromDirectory(staging, zip);

        var r = svc.Import(zip);

        Assert.False(r.Ok);
        // 失败的导入不得在模块目录里留残骸（否则清单页会出现一个装不上的幽灵）
        Assert.False(Directory.Exists(Path.Combine(ModuleCatalog.ModulesDir, "broken")));
        Assert.Empty(new ModuleCatalog().Scan());
    }
}
