using System;
using System.Collections.Generic;
using SideDesk.Framework;
using SideDesk.Services.Plugins;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PluginSettingsViewModel / PluginRowViewModel 单测（[UI-2] #72 Stage 4d 第二批）：
/// 设置-插件页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.xaml.cs</c>「插件管理」region 的命令式实现——建卡片、
/// 写禁用表、热重载插件、删目录全耦合在窗口里，与 UI 线程、AppSettings、磁盘强绑定，零测试覆盖。
/// 现在插件域经 <see cref="IPluginAdminSeam"/> 注入替身，确认框/提示框/宿主面板刷新经属性注入，
/// 因此完全脱离 WPF、磁盘与真实插件目录。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言比对「同一键的调用结果」。
/// </para>
/// </summary>
public class PluginSettingsViewModelTests
{
    private static PluginConfig MakeConfig(
        string id = "p1",
        string name = "测试插件",
        string version = "1.0.0",
        string? author = "作者",
        string? description = "自述",
        string icon = "🔌",
        string? sourceDirectory = @"C:\plugins\p1")
        => new()
        {
            Id = id,
            Name = name,
            Version = version,
            Author = author ?? "",
            Description = description ?? "",
            Icon = icon,
            SourceDirectory = sourceDirectory,
        };

    /// <summary>插件域替身：扫描/禁用表/启停/卸载/删目录/安装/设置入口全换成记录器</summary>
    private sealed class SpySeam : IPluginAdminSeam
    {
        public List<PluginConfig> Configs { get; set; } = new();

        public HashSet<string> Disabled { get; } = new();

        public List<(string Id, bool Enabled)> EnabledCalls { get; } = new();

        public List<string> Unloaded { get; } = new();

        public List<string> Forgotten { get; } = new();

        public List<string> DeletedFolders { get; } = new();

        public List<string> InstalledZips { get; } = new();

        /// <summary>有 HTML 设置页的插件 ID</summary>
        public HashSet<string> SettingsPages { get; } = new();

        /// <summary>删目录的返回；默认成功</summary>
        public (bool Ok, string? Error) DeleteResult { get; set; } = (true, null);

        public int ScanCalls { get; private set; }

        public List<PluginConfig> ScanAll()
        {
            ScanCalls++;
            return Configs;
        }

        public HashSet<string> DisabledIds() => Disabled;

        public void SetEnabled(string id, bool enabled)
        {
            EnabledCalls.Add((id, enabled));
            if (enabled) Disabled.Remove(id);
            else Disabled.Add(id);
        }

        public void Unload(string id) => Unloaded.Add(id);

        public void ForgetDisabled(string id)
        {
            Forgotten.Add(id);
            Disabled.Remove(id);
        }

        public (bool Ok, string? Error) DeleteFolder(string directory)
        {
            DeletedFolders.Add(directory);
            return DeleteResult;
        }

        public List<string> DeletedDataIds { get; } = new();

        public void DeletePluginData(string id) => DeletedDataIds.Add(id);

        public void InstallFromZip(string path) => InstalledZips.Add(path);

        public bool HasSettingsPage(PluginConfig config) => SettingsPages.Contains(config.Id);

        /// <summary>zip 窥探返回的权限（#438）</summary>
        public List<string> ZipPermissions { get; set; } = new();

        public List<string> PeekedZips { get; } = new();

        public List<string> PeekZipPermissions(string path)
        {
            PeekedZips.Add(path);
            return ZipPermissions;
        }
    }

    [Fact]
    public void 加载_映射启用态与设置入口_且不触发热重载()
    {
        var seam = new SpySeam();
        seam.Configs.Add(MakeConfig(id: "p1"));
        seam.Configs.Add(MakeConfig(id: "p2", author: null, description: null));
        seam.Disabled.Add("p2");
        seam.SettingsPages.Add("p2");

        var vm = new PluginSettingsViewModel(seam);
        vm.Load();

        Assert.Equal(2, vm.Plugins.Count);
        var first = vm.Plugins[0];
        Assert.Equal("p1", first.Id);
        Assert.True(first.IsEnabled);
        Assert.False(first.HasSettingsPage);
        Assert.True(first.HasDescription);

        var second = vm.Plugins[1];
        Assert.False(second.IsEnabled);
        Assert.True(second.HasSettingsPage);
        Assert.False(second.HasDescription);

        // 构建行不写回禁用表：否则每次进页面都会卸载重载一遍全部插件
        Assert.Empty(seam.EnabledCalls);
        Assert.False(vm.HasEmptyText);
    }

    [Fact]
    public void 行文案_含版本标识作者_作者缺失用未知作者键()
    {
        var seam = new SpySeam();
        seam.Configs.Add(MakeConfig(id: "p1", version: "2.3.1", author: "老王", icon: "🔌"));
        seam.Configs.Add(MakeConfig(id: "p2", author: null, icon: ""));

        var vm = new PluginSettingsViewModel(seam);
        vm.Load();

        Assert.Contains("2.3.1", vm.Plugins[0].Meta);
        Assert.Contains("p1", vm.Plugins[0].Meta);
        Assert.Contains("老王", vm.Plugins[0].Meta);
        Assert.Contains(Lang.T("settings.unknownAuthor"), vm.Plugins[1].Meta);
        // 空图标不显示多余空格
        Assert.DoesNotContain("  ", vm.Plugins[1].IconLine);
    }

    [Fact]
    public void 插件目录为空_给空态提示()
    {
        var vm = new PluginSettingsViewModel(new SpySeam());
        vm.Load();

        Assert.Empty(vm.Plugins);
        Assert.True(vm.HasEmptyText);
        Assert.Equal(Lang.T("settings.pluginDirEmpty"), vm.EmptyText);
    }

    [Fact]
    public void 拨动开关_写回禁用表并刷新宿主面板()
    {
        var seam = new SpySeam();
        seam.Configs.Add(MakeConfig(id: "p1"));
        var refreshes = 0;
        var vm = new PluginSettingsViewModel(seam) { RefreshHostPanels = () => refreshes++ };
        vm.Load();

        vm.Plugins[0].IsEnabled = false;

        Assert.Equal(("p1", false), seam.EnabledCalls[0]);
        Assert.Contains("p1", seam.Disabled);
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public void 删除_确认后卸载_清禁用表_删目录_重读列表()
    {
        var seam = new SpySeam();
        seam.Configs.Add(MakeConfig(id: "p1", sourceDirectory: @"C:\plugins\p1"));
        seam.Disabled.Add("p1");
        var refreshes = 0;
        var confirms = new List<(string Message, string Title)>();
        var vm = new PluginSettingsViewModel(seam)
        {
            ConfirmDelete = (message, title) => { confirms.Add((message, title)); return true; },
            RefreshHostPanels = () => refreshes++,
        };
        vm.Load();

        vm.Delete(vm.Plugins[0]);

        Assert.Single(confirms);
        Assert.Equal(Lang.TF("settings.deletePluginConfirm", "测试插件"), confirms[0].Message);
        Assert.Equal(Lang.T("settings.deletePlugin"), confirms[0].Title);
        Assert.Equal(new[] { "p1" }, seam.Unloaded);
        Assert.Equal(new[] { "p1" }, seam.Forgotten);
        Assert.Equal(new[] { @"C:\plugins\p1" }, seam.DeletedFolders);
        Assert.Equal(2, seam.ScanCalls);   // Load（进页面）+ Delete 后重读
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public void 删除_用户取消_不动插件也不重读列表()
    {
        var seam = new SpySeam();
        seam.Configs.Add(MakeConfig(id: "p1"));
        var vm = new PluginSettingsViewModel(seam) { ConfirmDelete = (_, _) => false };
        vm.Load();

        vm.Delete(vm.Plugins[0]);

        Assert.Empty(seam.Unloaded);
        Assert.Empty(seam.Forgotten);
        Assert.Empty(seam.DeletedFolders);
        Assert.Equal(1, seam.ScanCalls);
    }

    [Fact]
    public void 删除_目录删不掉_提示失败但仍重读列表()
    {
        var seam = new SpySeam { DeleteResult = (false, "文件被占用") };
        seam.Configs.Add(MakeConfig(id: "p1", sourceDirectory: @"C:\plugins\p1"));
        var messages = new List<(string Title, string Message)>();
        var vm = new PluginSettingsViewModel(seam)
        {
            ConfirmDelete = (_, _) => true,
            ShowMessage = (title, message) => messages.Add((title, message)),
        };
        vm.Load();

        vm.Delete(vm.Plugins[0]);

        Assert.Single(messages);
        Assert.Equal(Lang.T("common.deletionFailed"), messages[0].Title);
        Assert.Equal(Lang.TF("settings.deletePluginFolderFailed", "文件被占用"), messages[0].Message);
        Assert.Equal(2, seam.ScanCalls);
    }

    [Fact]
    public void 导入_选中文件即安装_取消则跳过()
    {
        var seam = new SpySeam();
        var vm = new PluginSettingsViewModel(seam);

        vm.PickZipFile = () => null;
        vm.Import();
        Assert.Empty(seam.InstalledZips);

        vm.PickZipFile = () => @"C:\下载\演示插件.zip";
        vm.Import();
        Assert.Equal(new[] { @"C:\下载\演示插件.zip" }, seam.InstalledZips);
    }

    [Fact]
    public void 设置入口命令_仅对有设置页的行可用()
    {
        var seam = new SpySeam();
        seam.Configs.Add(MakeConfig(id: "p1"));
        seam.Configs.Add(MakeConfig(id: "p2"));
        seam.SettingsPages.Add("p2");
        var opened = new List<string>();
        var vm = new PluginSettingsViewModel(seam) { OpenPluginSettings = cfg => opened.Add(cfg.Id) };
        vm.Load();

        var withSettings = vm.Plugins[1];
        var withoutSettings = vm.Plugins[0];

        Assert.True(vm.OpenPluginSettingsCommand.CanExecute(withSettings));
        Assert.False(vm.OpenPluginSettingsCommand.CanExecute(withoutSettings));
        Assert.False(vm.OpenPluginSettingsCommand.CanExecute(null));

        vm.OpenPluginSettingsCommand.Execute(withSettings);
        Assert.Equal(new[] { "p2" }, opened);
    }

    [Fact]
    public void 删除命令_只认插件行()
    {
        var vm = new PluginSettingsViewModel(new SpySeam());

        Assert.True(vm.DeleteCommand.CanExecute(new PluginRowViewModel(MakeConfig(), true, false)));
        Assert.False(vm.DeleteCommand.CanExecute(null));
        Assert.False(vm.DeleteCommand.CanExecute("不是行"));
    }

    [Fact]
    public void 市场与模块授权命令_转发到注入的钩子()
    {
        var market = 0;
        var auth = 0;
        var vm = new PluginSettingsViewModel(new SpySeam())
        {
            OpenMarket = () => market++,
            OpenModuleAuth = () => auth++,
        };

        vm.OpenMarketCommand.Execute(null);
        vm.OpenModuleAuthCommand.Execute(null);

        Assert.Equal(1, market);
        Assert.Equal(1, auth);
    }

    [Fact]
    public void 导入_有权限声明_未确认则不安装()
    {
        var seam = new SpySeam();
        seam.ZipPermissions.Add("ai");
        var vm = new PluginSettingsViewModel(seam);
        vm.PickZipFile = () => @"C:\plugins\hello.zip";
        bool confirmed = false;
        vm.ConfirmImport = (_, _) => { confirmed = true; return false; };

        vm.Import();

        Assert.True(confirmed);             // 弹了确认
        Assert.Empty(seam.InstalledZips);   // 未确认 → 不安装（#438）
    }

    [Fact]
    public void 导入_无权限声明_不弹确认直接安装()
    {
        var seam = new SpySeam();
        var vm = new PluginSettingsViewModel(seam);
        vm.PickZipFile = () => @"C:\plugins\hello.zip";
        bool confirmed = false;
        vm.ConfirmImport = (_, _) => { confirmed = true; return true; };

        vm.Import();

        Assert.False(confirmed);            // 无声明不打扰
        Assert.Single(seam.InstalledZips);
    }
}

