using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services.Plugins;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PluginMarketViewModel 单测：目录浏览、搜索过滤、安装/更新（含权限确认）、卸载、启停。
/// 插件域经 <see cref="IPluginMarketSeam"/> 注入替身，确认框/提示框/宿主刷新经属性注入，
/// 因此完全脱离 WPF、磁盘与网络。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言比对「同一键的调用结果」。
/// </summary>
public class PluginMarketViewModelTests
{
    private static PluginMarketCatalogEntry MakeEntry(
        string id = "p1",
        string name = "测试插件",
        string version = "1.0.0",
        string author = "作者",
        string description = "自述",
        string? minHostVersion = null,
        List<string>? permissions = null)
        => new()
        {
            Id = id,
            Name = name,
            Version = version,
            Author = author,
            Description = description,
            MinHostVersion = minHostVersion,
            Permissions = permissions ?? new List<string>(),
        };

    private static PluginConfig MakeConfig(string id = "p1", string version = "1.0.0")
        => new() { Id = id, Version = version, Name = id };

    /// <summary>插件市场域替身：目录/安装/卸载/启停全换成记录器</summary>
    private sealed class SpySeam : IPluginMarketSeam
    {
        public PluginMarketCatalog Catalog { get; set; } = new();
        public List<PluginConfig> Installed { get; } = new();
        public HashSet<string> Disabled { get; } = new() { };
        public string HostVersion { get; set; } = "9.9.9";

        public List<(string Id, IProgress<double>? Progress)> InstallCalls { get; } = new();
        public List<string> UninstallCalls { get; } = new();
        public List<(string Id, bool Enabled)> SetEnabledCalls { get; } = new();

        /// <summary>下次 InstallAsync 返回值；默认成功</summary>
        public PluginMarketService.InstallOutcome InstallResult { get; set; }
            = new(true, null, "");

        public int LoadCalls { get; private set; }

        public Task<PluginMarketCatalog> LoadCatalogAsync(bool forceRefresh)
        {
            LoadCalls++;
            return Task.FromResult(Catalog);
        }

        public Task<PluginMarketService.InstallOutcome> InstallAsync(
            PluginMarketCatalogEntry entry, IProgress<double>? progress)
        {
            InstallCalls.Add((entry.Id, progress));
            return Task.FromResult(InstallResult);
        }

        public List<PluginConfig> ScanInstalled() => Installed;

        public void Uninstall(string id) => UninstallCalls.Add(id);

        public void SetEnabled(string id, bool enabled)
        {
            SetEnabledCalls.Add((id, enabled));
            if (enabled) Disabled.Remove(id);
            else Disabled.Add(id);
        }

        public HashSet<string> DisabledIds() => Disabled;
    }

    private static PluginMarketViewModel MakeVm(SpySeam seam)
    {
        var vm = new PluginMarketViewModel(seam)
        {
            Confirm = (_, _) => true,
        };
        return vm;
    }

    // ── 刷新 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task 刷新_加载目录并映射安装状态()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1", version: "2.0.0"));
        seam.Catalog.Plugins.Add(MakeEntry(id: "p2"));
        seam.Installed.Add(MakeConfig(id: "p1", version: "1.0.0"));

        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        Assert.Equal(2, vm.Rows.Count);
        // p1 已装旧版 → 可更新
        Assert.True(vm.Rows[0].IsInstalled);
        Assert.True(vm.Rows[0].IsUpdateAvailable);
        Assert.Equal(Lang.T("market.update"), vm.Rows[0].ActionText);
        // p2 未装 → 可安装
        Assert.False(vm.Rows[1].IsInstalled);
        Assert.True(vm.Rows[1].CanInstall);
        Assert.Equal(Lang.T("market.install"), vm.Rows[1].ActionText);
        Assert.True(vm.HasRows);
    }

    [Fact]
    public async Task 刷新_目录为空_HasRows为假()
    {
        var vm = MakeVm(new SpySeam());
        await vm.RefreshAsync();

        Assert.Empty(vm.Rows);
        Assert.False(vm.HasRows);
    }

    [Fact]
    public async Task 刷新_宿主版本过低_标记HostTooOld且按钮不可点()
    {
        var seam = new SpySeam { HostVersion = "1.0.0" };
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1", minHostVersion: "2.0.0"));

        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        var row = vm.Rows[0];
        Assert.True(row.IsHostTooOld);
        Assert.False(row.CanAct);
        Assert.Equal(Lang.T("market.hostTooOldBadge"), row.ActionText);
    }

    // ── 搜索 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task 搜索_按名称ID作者过滤()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "desk-pet", name: "桌宠", author: "甲"));
        seam.Catalog.Plugins.Add(MakeEntry(id: "cleaner", name: "清理大师", author: "乙"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.SearchText = "桌宠";
        Assert.Single(vm.Rows);
        Assert.Equal("desk-pet", vm.Rows[0].Entry.Id);

        vm.SearchText = "cleaner";
        Assert.Single(vm.Rows);
        Assert.Equal("cleaner", vm.Rows[0].Entry.Id);

        vm.SearchText = "不存在";
        Assert.Empty(vm.Rows);
        Assert.False(vm.HasRows);

        vm.SearchText = "";
        Assert.Equal(2, vm.Rows.Count);
    }

    // ── 安装 / 更新 ──────────────────────────────────────────────────

    [Fact]
    public async Task 安装_权限确认取消_不调接缝()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1", permissions: new List<string> { "ai" }));
        var vm = new PluginMarketViewModel(seam) { Confirm = (_, _) => false };
        await vm.RefreshAsync();

        await vm.InstallOrUpdateAsync(vm.Rows[0]);

        Assert.Empty(seam.InstallCalls);
    }

    [Fact]
    public async Task 安装_无权限声明_不弹确认直接装()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1"));
        var confirms = 0;
        var vm = new PluginMarketViewModel(seam) { Confirm = (_, _) => { confirms++; return false; } };
        await vm.RefreshAsync();

        await vm.InstallOrUpdateAsync(vm.Rows[0]);

        Assert.Equal(0, confirms);
        Assert.Single(seam.InstallCalls);
    }

    [Fact]
    public async Task 安装_成功_提示并刷新宿主()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1"));
        var messages = new List<(string Title, string Message)>();
        var refreshes = 0;
        var vm = MakeVm(seam);
        vm.ShowMessage = (title, message) => messages.Add((title, message));
        vm.RefreshHostPluginList = () => refreshes++;
        await vm.RefreshAsync();

        await vm.InstallOrUpdateAsync(vm.Rows[0]);

        Assert.Single(seam.InstallCalls);
        Assert.Single(messages);
        Assert.Equal(Lang.T("market.pluginMarket"), messages[0].Title);
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public async Task 安装_失败_展示错误键()
    {
        var seam = new SpySeam
        {
            InstallResult = new PluginMarketService.InstallOutcome(false, null, "market.integrityCheckFailed"),
        };
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1"));
        var messages = new List<(string Title, string Message)>();
        var vm = MakeVm(seam);
        vm.ShowMessage = (title, message) => messages.Add((title, message));
        await vm.RefreshAsync();

        await vm.InstallOrUpdateAsync(vm.Rows[0]);

        Assert.Single(messages);
        Assert.Equal(Lang.T("market.integrityCheckFailed"), messages[0].Message);
    }

    [Fact]
    public async Task 安装_已是最新_按钮不可点()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1", version: "1.0.0"));
        seam.Installed.Add(MakeConfig(id: "p1", version: "1.0.0"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        Assert.False(vm.Rows[0].CanAct);
        await vm.InstallOrUpdateAsync(vm.Rows[0]);

        Assert.Empty(seam.InstallCalls);
    }

    // ── 卸载 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task 卸载_确认后调接缝并刷新宿主()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1"));
        seam.Installed.Add(MakeConfig(id: "p1"));
        var refreshes = 0;
        var vm = MakeVm(seam);
        vm.RefreshHostPluginList = () => refreshes++;
        await vm.RefreshAsync();

        vm.UninstallCommand.Execute(vm.Rows[0]);
        await Task.Delay(50); // Uninstall 内 fire-and-forget 刷新

        Assert.Equal(new[] { "p1" }, seam.UninstallCalls);
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public async Task 卸载_用户取消_不动插件()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1"));
        seam.Installed.Add(MakeConfig(id: "p1"));
        var vm = new PluginMarketViewModel(seam) { Confirm = (_, _) => false };
        await vm.RefreshAsync();

        vm.UninstallCommand.Execute(vm.Rows[0]);

        Assert.Empty(seam.UninstallCalls);
    }

    // ── 启停 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task 启用开关_写回接缝()
    {
        var seam = new SpySeam();
        seam.Catalog.Plugins.Add(MakeEntry(id: "p1"));
        seam.Installed.Add(MakeConfig(id: "p1"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.Rows[0].IsEnabled = false;

        Assert.Equal(("p1", false), seam.SetEnabledCalls[0]);
        Assert.Contains("p1", seam.Disabled);
    }
}
