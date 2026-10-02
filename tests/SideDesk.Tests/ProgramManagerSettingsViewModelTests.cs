using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ProgramManagerSettingsViewModel 单测（[UI-2] #72 Stage 4d 第五批）：
/// 设置-程序管理页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.xaml.cs</c> 的三段 region（系统安装应用 180 行 / 程序管理 81 行 /
/// 浏览器管理 179 行）：图标墙按 ActualWidth 算列数并建瓦片、注册表直接抓 <c>_app.ProgramRegistry</c>、
/// 浏览器卡片命令式拼装、还有一个模态窗，零测试覆盖。
/// 现在注册表经 <see cref="ProgramManagerSettingsViewModel.IProgramRegistrySeam"/>、
/// 已安装应用枚举经 <see cref="ProgramManagerSettingsViewModel.IInstalledAppsSeam"/> 注入替身，
/// 图标加载与线程编组也可注入——完全脱离 WPF、磁盘与真实注册表。
/// 测试宿主无语言词典，<c>Lang.T</c> 回退返回键本身 —— 断言比对同一键的调用结果。
/// </para>
/// </summary>
public class ProgramManagerSettingsViewModelTests
{
    /// <summary>程序注册表替身：内存表 + 调用记录</summary>
    private sealed class SpyRegistry : ProgramManagerSettingsViewModel.IProgramRegistrySeam
    {
        public List<ProgramEntry> ProgramsList { get; } = new();

        public List<BrowserConfig> BrowsersList { get; } = new();

        public string BaseDir { get; set; } = "";

        public List<string> SavedDirs { get; } = new();

        public List<string> RemovedPrograms { get; } = new();

        public List<string> RemovedBrowsers { get; } = new();

        public List<(string BrowserId, string ProfileId)> RemovedProfiles { get; } = new();

        public IReadOnlyList<ProgramEntry> Programs => ProgramsList;

        public IReadOnlyList<BrowserConfig> Browsers => BrowsersList;

        public string DefaultProfileBaseDir => BaseDir;

        public void SetDefaultProfileBaseDir(string directory)
        {
            BaseDir = directory;
            SavedDirs.Add(directory);
        }

        public ProgramEntry? AddProgram(string exePath)
        {
            var entry = new ProgramEntry { Name = Path.GetFileNameWithoutExtension(exePath), ExePath = exePath };
            ProgramsList.Add(entry);
            return entry;
        }

        public void RemoveProgram(string id)
        {
            RemovedPrograms.Add(id);
            ProgramsList.RemoveAll(p => p.Id == id);
        }

        public BrowserConfig? AddBrowser(string exePath)
        {
            var browser = new BrowserConfig { Name = Path.GetFileNameWithoutExtension(exePath), ExePath = exePath };
            BrowsersList.Add(browser);
            return browser;
        }

        public void RemoveBrowser(string id)
        {
            RemovedBrowsers.Add(id);
            BrowsersList.RemoveAll(b => b.Id == id);
        }

        public UserDataProfile? AddProfile(string browserId, string directory)
        {
            var browser = BrowsersList.Find(b => b.Id == browserId);
            if (browser == null) return null;
            var profile = new UserDataProfile { Name = Path.GetFileName(directory), Directory = directory };
            browser.Profiles.Add(profile);
            return profile;
        }

        public void RemoveProfile(string browserId, string profileId)
        {
            RemovedProfiles.Add((browserId, profileId));
            BrowsersList.Find(b => b.Id == browserId)?.Profiles.RemoveAll(p => p.Id == profileId);
        }
    }

    /// <summary>已安装应用替身：缓存列表 + 手动触发扫描回调</summary>
    private sealed class SpyApps : ProgramManagerSettingsViewModel.IInstalledAppsSeam
    {
        public List<InstalledAppsService.InstalledApp> Apps { get; } = new();

        public int EnsureLoadedCalls { get; private set; }

        private Action<IReadOnlyList<InstalledAppsService.InstalledApp>>? _pending;

        public IReadOnlyList<InstalledAppsService.InstalledApp> GetCached() => Apps;

        public void EnsureLoaded(Action<IReadOnlyList<InstalledAppsService.InstalledApp>> onScanned)
        {
            EnsureLoadedCalls++;
            _pending = onScanned;
        }

        /// <summary>模拟后台扫描完成</summary>
        public void PushScanned(IReadOnlyList<InstalledAppsService.InstalledApp> apps) => _pending?.Invoke(apps);
    }

    private static InstalledAppsService.InstalledApp App(string name, string? version = null, string? publisher = null)
        => new() { Name = name, IconPath = @"C:\icons\" + name + ".png", Version = version, Publisher = publisher };

    /// <summary>装配好的测试夹具</summary>
    private sealed class Fixture
    {
        public SpyRegistry Registry { get; } = new();

        public SpyApps Apps { get; } = new();

        /// <summary>图标加载器收到的路径</summary>
        public List<string> IconRequests { get; } = new();

        /// <summary>编组器是否立即执行</summary>
        public bool InlineInvoke { get; set; } = true;

        public List<Action> Marshalled { get; } = new();

        public object Icon { get; } = new object();

        public ProgramManagerSettingsViewModel Build() => new(
            registry: Registry,
            installedApps: Apps,
            loadIconAsync: path =>
            {
                IconRequests.Add(path ?? "");
                return Task.FromResult<object?>(Icon);
            },
            uiInvoke: action =>
            {
                Marshalled.Add(action);
                if (InlineInvoke) action();
            });
    }

    [Fact]
    public void 构造时_装载程序与浏览器与目录文案()
    {
        var f = new Fixture();
        f.Registry.ProgramsList.Add(new ProgramEntry { Name = "记事本", ExePath = @"C:\w\note.exe" });
        var browser = new BrowserConfig { Name = "Chrome", ExePath = @"C:\c\chrome.exe" };
        browser.Profiles.Add(new UserDataProfile { Name = "工作", Directory = @"C:\p\work" });
        f.Registry.BrowsersList.Add(browser);

        var vm = f.Build();

        var program = Assert.Single(vm.Programs);
        Assert.Equal("记事本", program.Name);
        Assert.False(vm.HasNoPrograms);

        var browserRow = Assert.Single(vm.Browsers);
        Assert.Equal("Chrome", browserRow.Name);
        var profile = Assert.Single(browserRow.Profiles);
        Assert.Equal("工作", profile.Name);
        Assert.Equal(browser.Id, profile.BrowserId);

        Assert.Equal(Lang.T("common.notSet"), vm.ProfileBaseDirText);
    }

    [Fact]
    public void 构造时_已设置的默认目录直接显示()
    {
        var f = new Fixture { Registry = { BaseDir = @"D:\profiles" } };

        var vm = f.Build();

        Assert.Equal(@"D:\profiles", vm.ProfileBaseDirText);
    }

    [Fact]
    public void 进页面_先渲染缓存再触发扫描()
    {
        var f = new Fixture();
        f.Apps.Apps.Add(App("A"));
        f.Apps.Apps.Add(App("B"));
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Equal(2, vm.InstalledAppTiles.Count);
        Assert.Equal(1, f.Apps.EnsureLoadedCalls);
        Assert.False(vm.HasNoInstalledApps);

        f.Apps.PushScanned(new[] { App("A"), App("B"), App("C") });

        Assert.Equal(3, vm.InstalledAppTiles.Count);
    }

    [Fact]
    public void 两行放不下_末尾出更多瓦片()
    {
        var f = new Fixture();
        for (int i = 0; i < 5; i++) f.Apps.Apps.Add(App("App" + i));
        var vm = f.Build();

        // 宽度 100 → 每行 2 格（100/46）→ 两行 4 格，扣掉「更多」只能显示 3 格
        vm.RenderForWidth(100);

        Assert.Equal(3, vm.InstalledAppTiles.Count);
        Assert.True(vm.ShowMoreTile);
        Assert.False(vm.HasNoInstalledApps);
    }

    [Fact]
    public void 没有已安装应用_显示提示且不出更多瓦片()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.RenderForWidth(400);

        Assert.Empty(vm.InstalledAppTiles);
        Assert.True(vm.HasNoInstalledApps);
        Assert.False(vm.ShowMoreTile);
    }

    [Fact]
    public void 宽度与数量都没变_不重建瓦片()
    {
        var f = new Fixture();
        f.Apps.Apps.Add(App("A"));
        var vm = f.Build();
        vm.RenderForWidth(400);
        var first = vm.InstalledAppTiles[0];

        vm.RenderForWidth(400);

        Assert.Same(first, vm.InstalledAppTiles[0]);
    }

    [Fact]
    public void 图标异步到达_回填到瓦片()
    {
        var f = new Fixture();
        f.Apps.Apps.Add(App("A"));
        var vm = f.Build();

        vm.RenderForWidth(400);

        Assert.Equal(new[] { @"C:\icons\A.png" }, f.IconRequests);
        Assert.Same(f.Icon, vm.InstalledAppTiles[0].Icon);
    }

    [Fact]
    public void 展开浮层_列出全部应用与版本发行者()
    {
        var f = new Fixture();
        f.Apps.Apps.Add(App("A", "1.2.3", "Acme"));
        f.Apps.Apps.Add(App("B"));
        var vm = f.Build();

        vm.ShowAllAppsCommand.Execute(null);

        Assert.True(vm.IsAllAppsOpen);
        Assert.Equal(2, vm.AllAppRows.Count);
        Assert.Equal("1.2.3  Acme", vm.AllAppRows[0].Sub);
        Assert.Equal("", vm.AllAppRows[1].Sub);            // 版本与发行者都空 → 不显示副标题
        Assert.Same(f.Icon, vm.AllAppRows[1].Icon);
    }

    [Fact]
    public void 添加程序_选中文件才入表_取消则不动()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.PickProgramExe = () => null;
        vm.AddProgramCommand.Execute(null);
        Assert.Empty(vm.Programs);

        vm.PickProgramExe = () => @"C:\apps\demo.exe";
        vm.AddProgramCommand.Execute(null);

        var program = Assert.Single(vm.Programs);
        Assert.Equal("demo", program.Name);
        Assert.Equal(@"C:\apps\demo.exe", program.ExePath);
    }

    [Fact]
    public void 删除程序_移除并刷新到空态()
    {
        var f = new Fixture();
        f.Registry.ProgramsList.Add(new ProgramEntry { Name = "记事本", ExePath = @"C:\w\note.exe" });
        var vm = f.Build();

        vm.RemoveProgramCommand.Execute(vm.Programs[0]);

        Assert.Single(f.Registry.RemovedPrograms);
        Assert.Empty(vm.Programs);
        Assert.True(vm.HasNoPrograms);
    }

    [Fact]
    public void 浏览器_添加删除浏览器与UserData()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.PickBrowserExe = () => @"C:\c\chrome.exe";
        vm.AddBrowserCommand.Execute(null);
        var browser = Assert.Single(vm.Browsers);
        Assert.Equal("chrome", browser.Name);

        vm.PickUserDataDir = () => @"D:\ud\work";
        vm.AddProfileCommand.Execute(vm.Browsers[0]);
        var profile = Assert.Single(vm.Browsers[0].Profiles);
        Assert.Equal("work", profile.Name);

        vm.RemoveProfileCommand.Execute(vm.Browsers[0].Profiles[0]);
        Assert.Empty(vm.Browsers[0].Profiles);
        Assert.Single(f.Registry.RemovedProfiles);

        vm.RemoveBrowserCommand.Execute(vm.Browsers[0]);
        Assert.Empty(vm.Browsers);
        Assert.Single(f.Registry.RemovedBrowsers);
    }

    [Fact]
    public void 选默认目录_写回注册表并就地更新文案()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.PickProfileBaseDir = () => @"D:\profiles";
        vm.SelectProfileBaseDirCommand.Execute(null);

        Assert.Equal(new[] { @"D:\profiles" }, f.Registry.SavedDirs);
        Assert.Equal(@"D:\profiles", vm.ProfileBaseDirText);
    }

    [Fact]
    public void 行命令_参数不是行模型时安静返回()
    {
        var f = new Fixture();
        f.Registry.ProgramsList.Add(new ProgramEntry { Name = "记事本", ExePath = @"C:\w\note.exe" });
        f.Registry.BrowsersList.Add(new BrowserConfig { Name = "Chrome", ExePath = @"C:\c\chrome.exe" });
        var vm = f.Build();

        vm.RemoveProgramCommand.Execute(null);
        vm.RemoveBrowserCommand.Execute(null);
        vm.AddProfileCommand.Execute("不是行");
        vm.RemoveProfileCommand.Execute("不是行");

        Assert.Empty(f.Registry.RemovedPrograms);
        Assert.Empty(f.Registry.RemovedBrowsers);
        Assert.Empty(f.Registry.RemovedProfiles);
        Assert.Single(vm.Programs);
        Assert.Single(vm.Browsers);
    }

    [Fact]
    public void 扫描回调_经注入的编组器回主线程()
    {
        var f = new Fixture { InlineInvoke = false };
        var vm = f.Build();
        vm.OnPageShown();
        Assert.Empty(vm.InstalledAppTiles);

        f.Apps.PushScanned(new[] { App("A") });

        Assert.Empty(vm.InstalledAppTiles);      // 未经编组器执行前不落瓦片
        Assert.Single(f.Marshalled);

        f.Marshalled[0]();

        Assert.Single(vm.InstalledAppTiles);
    }
}
