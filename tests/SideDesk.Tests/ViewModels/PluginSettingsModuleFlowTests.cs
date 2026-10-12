using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.Services.Plugins;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests.ViewModels;

/// <summary>
/// 设置页「第三方模块」**导入流程**的验收（#657）。
///
/// <para>形态同 REA（morluto/rea）的 acceptance：一条用例走完 导入 → 重复导入 → 卸载，
/// 每一步断言**调用方已有的东西没被动**；失败与取消路径断言**现状不变**。</para>
///
/// <para>走的是**真** <see cref="ModuleAdminSeam"/>（落到临时目录），只把「选文件 / 确认框 /
/// 提示框」与插件侧换成替身——即"UI 之下那一层全真"，这才能验到流程本身。</para>
/// </summary>
public sealed class PluginSettingsModuleFlowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sidek-mod-flow-" + Guid.NewGuid().ToString("N"));
    private readonly string? _prevCatalog = ModuleCatalog.DirOverride;
    private readonly string? _prevAuth = ModuleAuthorizationStore.DirOverride;

    public PluginSettingsModuleFlowTests()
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

    // ---------- 替身：插件侧（本组用例不关心插件） ----------

    private sealed class StubPluginSeam : IPluginAdminSeam
    {
        public List<PluginConfig> ScanAll() => new();
        public HashSet<string> DisabledIds() => new();
        public void SetEnabled(string id, bool enabled) { }
        public void Unload(string id) { }
        public void ForgetDisabled(string id) { }
        public void DeletePluginData(string id) { }
        public (bool Ok, string? Error) DeleteFolder(string directory) => (true, null);
        public void InstallFromZip(string path) { }
        public bool HasSettingsPage(PluginConfig config) => false;
        public List<string> PeekZipPermissions(string path) => new();
    }

    /// <summary>一套「真导入服务 + 替身对话框」的页面环境。</summary>
    private sealed class Page
    {
        public required PluginSettingsViewModel Vm { get; init; }
        public List<(string Title, string Message)> Messages { get; } = new();
        public List<string> Confirmations { get; } = new();
    }

    private Page NewPage()
    {
        var vm = new PluginSettingsViewModel(new StubPluginSeam(), new ModuleAdminSeam());
        var page = new Page { Vm = vm };
        vm.ShowMessage = (title, message) => page.Messages.Add((title, message));
        vm.ConfirmDelete = (message, title) => { page.Confirmations.Add(message); return true; };
        return page;
    }

    // ---------- 夹具 ----------

    private string MakeZip(string id, string payload = "payload", string? entry = null)
    {
        var staging = Path.Combine(_root, "stage-" + id + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var entryName = entry ?? id + ".exe";
        File.WriteAllText(Path.Combine(staging, "module.json"),
            $"{{\"id\":\"{id}\",\"name\":\"{id}\",\"version\":\"1.0.0\",\"entry\":\"{entryName}\"}}");
        if (entry == null) File.WriteAllText(Path.Combine(staging, entryName), payload);
        var zip = Path.Combine(_root, id + "-" + Guid.NewGuid().ToString("N") + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);
        return zip;
    }

    private static string[] Ids(PluginSettingsViewModel vm) => vm.Modules.Select(m => m.Id).ToArray();

    // ---------- 用例 ----------

    [Fact]
    public void 导入_列表出现新模块_既有条目原样()
    {
        new ModuleInstallService().Import(MakeZip("alpha"));   // 先装一个"既有模块"
        var page = NewPage();
        page.Vm.Load();
        var beforeMeta = page.Vm.Modules.Single(m => m.Id == "alpha").Meta;

        page.Vm.PickZipFile = () => MakeZip("gamma");
        page.Vm.ImportModule();

        Assert.Equal(new[] { "alpha", "gamma" }, Ids(page.Vm));
        // 既有条目内容原样（重绘会重建行对象，所以比内容不比实例）
        Assert.Equal(beforeMeta, page.Vm.Modules.Single(m => m.Id == "alpha").Meta);
        Assert.Single(page.Messages);          // 只提示一次导入成功
    }

    [Fact]
    public void 重复导入同一模块_列表幂等()
    {
        var page = NewPage();
        page.Vm.Load();

        var zip = MakeZip("gamma");
        page.Vm.PickZipFile = () => zip;
        page.Vm.ImportModule();
        var first = Ids(page.Vm);

        page.Vm.ImportModule();

        Assert.Equal(first, Ids(page.Vm));
        Assert.Equal(2, page.Messages.Count);   // 两次都如实提示
    }

    [Fact]
    public void 卸载_列表回到导入之前()
    {
        new ModuleInstallService().Import(MakeZip("alpha"));
        var page = NewPage();
        page.Vm.Load();
        var beforeIds = Ids(page.Vm);

        page.Vm.PickZipFile = () => MakeZip("gamma");
        page.Vm.ImportModule();
        var gamma = page.Vm.Modules.Single(m => m.Id == "gamma");

        page.Vm.UninstallModule(gamma);

        Assert.Equal(beforeIds, Ids(page.Vm));
        Assert.Single(page.Confirmations);       // 卸载前问过一次
    }

    [Fact]
    public void 用户取消选文件_无任何副作用()
    {
        new ModuleInstallService().Import(MakeZip("alpha"));
        var page = NewPage();
        page.Vm.Load();
        var beforeIds = Ids(page.Vm);

        page.Vm.PickZipFile = () => null;        // 取消
        page.Vm.ImportModule();

        Assert.Equal(beforeIds, Ids(page.Vm));
        Assert.Empty(page.Messages);             // 取消不是失败，不该弹提示
    }

    [Fact]
    public void 导入失败_给提示且现状不变()
    {
        new ModuleInstallService().Import(MakeZip("alpha"));
        var page = NewPage();
        page.Vm.Load();
        var beforeIds = Ids(page.Vm);

        // 清单声明了包里没有的 entry → 导入必失败
        page.Vm.PickZipFile = () => MakeZip("broken", entry: "not-in-package.exe");
        page.Vm.ImportModule();

        Assert.Equal(beforeIds, Ids(page.Vm));   // 失败不该改动列表
        Assert.Single(page.Messages);            // 且必须**说出来**，不能静默
    }

    [Fact]
    public void 卸载不存在的模块_如实报失败而不假装成功()
    {
        var page = NewPage();
        page.Vm.Load();

        page.Vm.UninstallModule(new ModuleRowViewModel(
            new ModuleManifest { Id = "ghost", Name = "ghost", Entry = "ghost.exe" }, "undecided"));

        Assert.Single(page.Confirmations);   // 问过了（用户确认的是"名字"，不是"它存在"）
        Assert.Single(page.Messages);        // 失败必须说出来，不能静默当成功
        Assert.Empty(page.Vm.Modules);
    }
}
