using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AboutSettingsViewModel 单测（[UI-2] #72 Stage 4d 第四批）：设置-关于页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一页是 <c>SettingsWindow.xaml.cs</c>「自动更新」region 加 XAML 里一堆 x:Name 控件的
/// 命令式实现——版本号直读进程文件、更新流程直抓 <c>VelopackUpdateService</c> 单例、
/// 事件在窗口里 Dispatcher.Invoke 回写控件，零测试覆盖。
/// 现在更新服务经 <see cref="AboutSettingsViewModel.IUpdateService"/> 注入替身，
/// 版本 / 图标 / 设置读写 / 语言判定 / 线程编组全部可注入，完全脱离 WPF、Velopack 与真实进程。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键（TF 会把参数填进去）——断言比对同一调用的结果。
/// </para>
/// </summary>
public class AboutSettingsViewModelTests
{
    /// <summary>更新服务替身：可推事件、可注入异常与结果</summary>
    private sealed class SpyUpdate : AboutSettingsViewModel.IUpdateService
    {
        public bool IsUpdateReady { get; set; }

        public object? ReadyUpdateInfo { get; set; }

        /// <summary>CheckForUpdatesAsync 的返回；null 表示已是最新</summary>
        public object? CheckResult { get; set; }

        public bool DownloadResult { get; set; } = true;

        public Exception? CheckThrows { get; set; }

        public Exception? ApplyThrows { get; set; }

        public List<string> Calls { get; } = new();

        public List<object> Applied { get; } = new();

        public event Action<int>? DownloadProgressChanged;

        public event Action<string>? UpdateStatusChanged;

        public event Action? UpdateReadyChanged;

        public Task<object?> CheckForUpdatesAsync()
        {
            Calls.Add("check");
            if (CheckThrows != null) throw CheckThrows;
            return Task.FromResult(CheckResult);
        }

        public Task<bool> DownloadUpdatesAsync(object updateInfo)
        {
            Calls.Add("download");
            return Task.FromResult(DownloadResult);
        }

        public void ApplyAndRestart(object updateInfo)
        {
            Calls.Add("apply");
            if (ApplyThrows != null) throw ApplyThrows;
            Applied.Add(updateInfo);
        }

        public void RaiseStatus(string status) => UpdateStatusChanged?.Invoke(status);

        public void RaiseProgress(int progress) => DownloadProgressChanged?.Invoke(progress);

        public void RaiseReady() => UpdateReadyChanged?.Invoke();
    }

    /// <summary>装配好的测试夹具</summary>
    private sealed class Fixture
    {
        public SpyUpdate Update { get; } = new();

        public (string Product, string File)? Versions { get; set; } = ("1.2.3", "1.2.3.4567");

        public object? Icon { get; set; } = new object();

        public bool AutoUpdate { get; set; } = true;

        public bool Chinese { get; set; } = true;

        /// <summary>编组器是否立即执行（模拟 Dispatcher 立即回主线程）</summary>
        public bool InlineInvoke { get; set; } = true;

        public List<Action> Marshalled { get; } = new();

        public List<bool> SavedAutoUpdate { get; } = new();

        public List<string> QrOpened { get; } = new();

        public List<string> OpenedUrls { get; } = new();

        public List<(string Title, string Message)> Messages { get; } = new();

        public AboutSettingsViewModel Build() => new(
            update: Update,
            loadVersions: () => Versions,
            loadIcon: () => Icon,
            loadAutoUpdate: () => AutoUpdate,
            saveAutoUpdate: v => SavedAutoUpdate.Add(v),
            showSupportLinks: () => Chinese,
            uiInvoke: action =>
            {
                Marshalled.Add(action);
                if (InlineInvoke) action();
            })
        {
            ShowQrDialog = () => QrOpened.Add("qr"),
            OpenUrl = url => OpenedUrls.Add(url),
            ShowMessage = (title, message) => Messages.Add((title, message)),
        };
    }

    [Fact]
    public void 构造时_填版本行与图标_初始化不落盘()
    {
        var f = new Fixture();
        var vm = f.Build();

        Assert.Equal(Lang.TF("settings.productVersionLabel", "1.2.3"), vm.VersionText);
        Assert.Equal(Lang.TF("settings.fileVersionLabel", "1.2.3.4567"), vm.FileVersionText);
        Assert.NotNull(vm.IconSource);
        Assert.True(vm.HasIcon);
        Assert.True(vm.AutoUpdateEnabled);
        Assert.Empty(f.SavedAutoUpdate);                                  // 设置初值不该写盘
        Assert.Equal(Lang.T("settings.checkUpdateAction"), vm.StatusText); // 等于旧 XAML 的静态文案
        Assert.False(vm.ApplyPanelVisible);
        Assert.False(vm.DownloadProgressVisible);
    }

    [Fact]
    public void 版本读取失败_两行留空且图标隐藏()
    {
        var f = new Fixture { Versions = null, Icon = null };
        var vm = f.Build();

        Assert.Equal("", vm.VersionText);
        Assert.Equal("", vm.FileVersionText);
        Assert.Null(vm.IconSource);
        Assert.False(vm.HasIcon);
    }

    [Fact]
    public void 进页面_按语言决定支持链接显隐()
    {
        var zh = new Fixture { Chinese = true }.Build();
        zh.OnPageShown();
        Assert.True(zh.ShowSupportLinks);

        var en = new Fixture { Chinese = false }.Build();
        Assert.False(en.ShowSupportLinks);   // 构造时不显示
        en.OnPageShown();
        Assert.False(en.ShowSupportLinks);
    }

    [Fact]
    public void 拨动自动更新开关_立刻落盘()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.AutoUpdateEnabled = false;

        Assert.Equal(new[] { false }, f.SavedAutoUpdate);
    }

    [Fact]
    public async Task 检查更新_有新版本_自动下载并按进度更新界面()
    {
        var f = new Fixture();
        var info = new object();
        f.Update.CheckResult = info;
        var vm = f.Build();

        await vm.CheckForUpdatesAsync();

        Assert.Equal(new[] { "check", "download" }, f.Update.Calls);
        Assert.True(vm.DownloadProgressVisible);
        Assert.Equal(0d, vm.ProgressValue);
        Assert.Equal("0%", vm.ProgressText);
        Assert.False(vm.ApplyPanelVisible);

        f.Update.RaiseProgress(42);
        Assert.Equal(42d, vm.ProgressValue);
        Assert.Equal("42%", vm.ProgressText);
        Assert.True(vm.DownloadProgressVisible);
        Assert.False(vm.ApplyPanelVisible);

        f.Update.RaiseProgress(100);
        Assert.False(vm.DownloadProgressVisible);
        Assert.True(vm.ApplyPanelVisible);
    }

    [Fact]
    public async Task 检查更新_已是最新_不进下载流程()
    {
        var f = new Fixture { Update = { CheckResult = null } };
        var vm = f.Build();

        await vm.CheckForUpdatesAsync();

        Assert.Equal(new[] { "check" }, f.Update.Calls);
        Assert.False(vm.DownloadProgressVisible);
        Assert.Empty(f.Messages);
    }

    [Fact]
    public async Task 检查更新_下载失败_收起进度区()
    {
        var f = new Fixture();
        f.Update.CheckResult = new object();
        f.Update.DownloadResult = false;
        var vm = f.Build();

        await vm.CheckForUpdatesAsync();

        Assert.False(vm.DownloadProgressVisible);
    }

    [Fact]
    public async Task 检查更新_抛异常_状态行给出失败文案()
    {
        var f = new Fixture();
        f.Update.CheckThrows = new InvalidOperationException("网络不可达");
        var vm = f.Build();

        await vm.CheckForUpdatesAsync();

        Assert.Equal(Lang.TF("settings.checkFailed", "网络不可达"), vm.StatusText);
    }

    [Fact]
    public void 状态事件_写进状态行()
    {
        var f = new Fixture();
        var vm = f.Build();

        f.Update.RaiseStatus("正在下载 42%");

        Assert.Equal("正在下载 42%", vm.StatusText);
    }

    [Fact]
    public void 就绪事件_显示重启区并禁用检查按钮()
    {
        var f = new Fixture();
        var vm = f.Build();
        Assert.True(vm.CheckUpdateCommand.CanExecute(null));   // 未就绪时可点

        f.Update.IsUpdateReady = true;
        f.Update.RaiseReady();

        Assert.True(vm.ApplyPanelVisible);
        Assert.False(vm.CheckUpdateCommand.CanExecute(null));
    }

    [Fact]
    public void 构造时更新已就绪_直接显示重启区并禁用检查按钮()
    {
        var f = new Fixture();
        f.Update.IsUpdateReady = true;
        f.Update.ReadyUpdateInfo = new object();

        var vm = f.Build();

        Assert.True(vm.ApplyPanelVisible);
        Assert.Equal(Lang.T("settings.updateReadyRestart"), vm.StatusText);
        Assert.False(vm.CheckUpdateCommand.CanExecute(null));
    }

    [Fact]
    public void 应用更新_就绪句柄优先于本次检查到的()
    {
        var f = new Fixture();
        var ready = new object();
        f.Update.ReadyUpdateInfo = ready;
        var vm = f.Build();

        vm.ApplyUpdateAndRestart();

        Assert.Equal(new[] { ready }, f.Update.Applied);
    }

    [Fact]
    public async Task 应用更新_用本次检查到的版本兜底()
    {
        var f = new Fixture();
        var info = new object();
        f.Update.CheckResult = info;
        var vm = f.Build();
        await vm.CheckForUpdatesAsync();

        vm.ApplyUpdateAndRestart();

        Assert.Equal(new[] { info }, f.Update.Applied);
    }

    [Fact]
    public void 应用更新_没有可用更新_提示后不动()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ApplyUpdateAndRestart();

        Assert.Empty(f.Update.Applied);
        var msg = Assert.Single(f.Messages);
        Assert.Equal(Lang.T("common.notice"), msg.Title);
        Assert.Equal(Lang.T("settings.noUpdateInformationFound"), msg.Message);
    }

    [Fact]
    public void 应用更新_抛异常_提示错误()
    {
        var f = new Fixture();
        f.Update.ReadyUpdateInfo = new object();
        f.Update.ApplyThrows = new InvalidOperationException("权限不足");
        var vm = f.Build();

        vm.ApplyUpdateAndRestart();

        var msg = Assert.Single(f.Messages);
        Assert.Equal(Lang.T("common.error"), msg.Title);
        Assert.Equal(Lang.TF("settings.applyUpdateRestartFailed", "权限不足"), msg.Message);
    }

    [Fact]
    public void 支持链接命令_转发到注入的钩子()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ContactSupportCommand.Execute(null);
        vm.OpenCommunityCommand.Execute(null);

        Assert.Equal(new[] { "qr" }, f.QrOpened);
        Assert.Equal(new[] { "https://support.qq.com/products/801966" }, f.OpenedUrls);
    }

    [Fact]
    public void 更新事件_经注入的编组器回主线程()
    {
        var f = new Fixture { InlineInvoke = false };
        var vm = f.Build();
        var before = vm.StatusText;

        f.Update.RaiseStatus("后台推来的状态");

        Assert.Equal(before, vm.StatusText);      // 未经编组器执行前不落状态
        Assert.Single(f.Marshalled);

        f.Marshalled[0]();

        Assert.Equal("后台推来的状态", vm.StatusText);
    }
}
