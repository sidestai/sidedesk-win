using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.Services.Market;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AgentToolMarketViewModel 单测：目录浏览、搜索、本机探测映射、npm 安装确认流、manual 官网引导。
/// 域经 <see cref="IAgentToolMarketSeam"/> 注入替身，确认框/提示框经属性注入，完全脱离 WPF、磁盘与网络。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言比对「同一键的调用结果」。
/// </summary>
public class AgentToolMarketViewModelTests
{
    private static AgentToolMarketCatalogEntry MakeNpmEntry(
        string id = "claude",
        string name = "Claude Code",
        string package = "@anthropic-ai/claude-code",
        string command = "npm install -g @anthropic-ai/claude-code") => new()
    {
        Id = id,
        Name = name,
        Vendor = "Anthropic",
        Install = new AgentToolInstall { Kind = "npm", Package = package, DisplayCommand = command },
    };

    private static AgentToolMarketCatalogEntry MakeManualEntry(
        string id = "qoder",
        string name = "Qoder",
        string homepage = "https://qoder.com") => new()
    {
        Id = id,
        Name = name,
        Vendor = "Alibaba",
        Homepage = homepage,
    };

    /// <summary>Agent 工具市场域替身：加载/探测/安装/外链全换成记录器</summary>
    private sealed class SpySeam : IAgentToolMarketSeam
    {
        public AgentToolMarketCatalog Catalog { get; set; } = new();
        public Dictionary<string, bool> InstalledMap { get; } = new();
        public AgentCliInstaller.InstallResult InstallResult { get; set; } =
            new(true, 0, "added 1 package", "npm install -g test");
        public List<string> InstalledIds { get; } = new();
        public List<string> OpenedUrls { get; } = new();
        public int LoadCalls { get; private set; }

        public Task<AgentToolMarketCatalog> LoadCatalogAsync(bool forceRefresh)
        {
            LoadCalls++;
            return Task.FromResult(Catalog);
        }

        public bool DetectInstalled(AgentToolMarketCatalogEntry entry)
            => InstalledMap.GetValueOrDefault(entry.Id);

        public Task<AgentCliInstaller.InstallResult> InstallAsync(AgentToolMarketCatalogEntry entry)
        {
            InstalledIds.Add(entry.Id);
            return Task.FromResult(InstallResult);
        }

        public void OpenUrl(string url) => OpenedUrls.Add(url);
    }

    private static AgentToolMarketViewModel MakeVm(SpySeam seam) => new(seam);

    // ── 刷新与探测映射 ────────────────────────────────────────────────

    [Fact]
    public async Task 刷新_加载目录并按探测结果置位已安装()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        seam.Catalog.Tools.Add(MakeManualEntry());
        seam.InstalledMap["claude"] = true;
        var vm = MakeVm(seam);

        await vm.RefreshAsync();

        Assert.Equal(2, vm.Rows.Count);
        var claude = vm.Rows.Single(r => r.Entry.Id == "claude");
        var qoder = vm.Rows.Single(r => r.Entry.Id == "qoder");
        Assert.True(claude.IsInstalled);
        Assert.False(qoder.IsInstalled);
        Assert.Equal(Lang.T("agentMarket.installed"), claude.ActionText);
        Assert.Equal(Lang.TF("agentMarket.catalogLoaded", 2), vm.StatusText);
    }

    [Fact]
    public async Task 刷新_已安装的npm条目_主按钮文案为已安装()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        seam.InstalledMap["claude"] = true;
        var vm = MakeVm(seam);

        await vm.RefreshAsync();

        // 未装 npm 条目文案是「安装」，已装翻转为「已安装」
        Assert.NotEqual(Lang.T("market.install"), vm.Rows[0].ActionText);
        Assert.Equal(Lang.T("agentMarket.installed"), vm.Rows[0].ActionText);
    }

    // ── 搜索 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task 搜索_按关键字过滤()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        seam.Catalog.Tools.Add(MakeManualEntry());
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.SearchText = "qoder";

        Assert.Single(vm.Rows);
        Assert.Equal("qoder", vm.Rows[0].Entry.Id);
    }

    // ── manual 条目：官网引导 ─────────────────────────────────────────

    [Fact]
    public async Task 主按钮_manual条目_直接开官网不弹确认()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeManualEntry());
        var vm = MakeVm(seam);
        var confirmed = false;
        vm.Confirm = (_, _) => { confirmed = true; return true; };
        await vm.RefreshAsync();

        vm.ActionCommand.Execute(vm.Rows[0]);

        Assert.False(confirmed);
        Assert.Single(seam.OpenedUrls);
        Assert.Equal("https://qoder.com", seam.OpenedUrls[0]);
        Assert.Empty(seam.InstalledIds);
    }

    [Fact]
    public async Task 官网按钮_无官网不动作_有官网则打开()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry()); // npm 测试条目未填 homepage
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.HomepageCommand.Execute(vm.Rows[0]);
        Assert.Empty(seam.OpenedUrls); // 无官网（workbuddy 等）：点击无事发生

        seam.Catalog.Tools[0].Homepage = "https://anthropic.com";
        vm.HomepageCommand.Execute(vm.Rows[0]);
        Assert.Single(seam.OpenedUrls);
        Assert.Equal("https://anthropic.com", seam.OpenedUrls[0]);
    }

    // ── npm 条目：确认后安装 ──────────────────────────────────────────

    [Fact]
    public async Task 主按钮_npm条目_确认正文含真实命令后安装并置位()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        var vm = MakeVm(seam);
        string? confirmBody = null;
        vm.Confirm = (body, _) => { confirmBody = body; return true; };
        string? shown = null;
        vm.ShowMessage = (_, msg) => shown = msg;
        await vm.RefreshAsync();

        vm.ActionCommand.Execute(vm.Rows[0]);

        Assert.Equal(Lang.TF("agentMarket.confirmInstallBody", "npm install -g @anthropic-ai/claude-code"), confirmBody);
        Assert.Single(seam.InstalledIds);
        Assert.Equal("claude", seam.InstalledIds[0]);
        Assert.True(vm.Rows[0].IsInstalled);
        Assert.False(vm.Rows[0].IsBusy);
        Assert.Equal(Lang.TF("agentMarket.installSuccess", "Claude Code"), shown);
    }

    [Fact]
    public async Task 主按钮_取消确认_不触达安装接缝()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        var vm = MakeVm(seam);
        vm.Confirm = (_, _) => false;
        await vm.RefreshAsync();

        vm.ActionCommand.Execute(vm.Rows[0]);

        Assert.Empty(seam.InstalledIds);
        Assert.False(vm.Rows[0].IsInstalled);
    }

    [Fact]
    public async Task 主按钮_安装失败_提示退出码与输出尾部()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        seam.InstallResult = new AgentCliInstaller.InstallResult(false, 1, "npm ERR! network", "npm install -g x");
        var vm = MakeVm(seam);
        vm.Confirm = (_, _) => true;
        string? shown = null;
        vm.ShowMessage = (_, msg) => shown = msg;
        await vm.RefreshAsync();

        vm.ActionCommand.Execute(vm.Rows[0]);

        Assert.False(vm.Rows[0].IsInstalled);
        Assert.Equal(Lang.TF("agent.install.failed", 1, "npm ERR! network"), shown);
    }

    [Fact]
    public async Task 主按钮_无npm_提示先装Node()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        seam.InstallResult = new AgentCliInstaller.InstallResult(false, AgentCliInstaller.ExitCodeNoNpm, "", "");
        var vm = MakeVm(seam);
        vm.Confirm = (_, _) => true;
        string? shown = null;
        vm.ShowMessage = (_, msg) => shown = msg;
        await vm.RefreshAsync();

        vm.ActionCommand.Execute(vm.Rows[0]);

        Assert.False(vm.Rows[0].IsInstalled);
        Assert.Equal(Lang.T("agentMarket.noNpm"), shown);
        Assert.Equal(Lang.T("agentMarket.noNpm"), vm.StatusText);
    }

    [Fact]
    public async Task 主按钮_已安装条目_点击无副作用()
    {
        var seam = new SpySeam();
        seam.Catalog.Tools.Add(MakeNpmEntry());
        seam.InstalledMap["claude"] = true;
        var vm = MakeVm(seam);
        var confirmed = false;
        vm.Confirm = (_, _) => { confirmed = true; return true; };
        await vm.RefreshAsync();

        vm.ActionCommand.Execute(vm.Rows[0]);

        Assert.False(confirmed);
        Assert.Empty(seam.InstalledIds);
        Assert.Empty(seam.OpenedUrls);
    }
}
