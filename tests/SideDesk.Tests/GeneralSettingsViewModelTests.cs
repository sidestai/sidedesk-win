using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// GeneralSettingsViewModel（设置-通用页）单测（[UI-2] #72 Stage 4d 第十三批）。
/// <para>
/// 整改前这些流程散在 <c>SettingsWindow.xaml.cs</c> 里：初值由跨全页的 <c>LoadCurrentSettings()</c>
/// 填充，停靠配置卡片靠命令式建 UI（无法测试），零测试覆盖。现在设置与服务调用经
/// <see cref="IGeneralSeam"/> 注入替身；提示框与「语言切换后重建外观页配色主题下拉」经属性注入。
/// 文本断言一律用 <c>Lang.T</c> 现算期望值。
/// </para>
/// </summary>
public class GeneralSettingsViewModelTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    private sealed class SpySeam : IGeneralSeam
    {
        public bool PerVirtualDesktop { get; set; }
        public bool SoftwareRender { get; set; }
        public string AiMode { get; set; } = "web";
        public string AgentEngineId { get; set; } = "";
        public string Lang { get; set; } = "auto";
        public bool Floating { get; set; }
        public bool VdAvailable { get; set; }
        public Guid CurrentDesktop { get; set; } = Guid.Empty;
        public List<DesktopOption> DesktopList { get; } = new();
        public List<MonitorDockState> Monitors { get; } = new();
        public string McpStatus { get; set; } = "状态文本";
        public (bool ok, string msg) DownloadResult { get; set; } = (true, "下载完成");
        public List<string> Calls { get; } = new();

        public bool EnablePerVirtualDesktop
        {
            get => PerVirtualDesktop;
            set { Calls.Add("perDesktop:" + value); PerVirtualDesktop = value; }
        }

        public bool ForceSoftwareRendering
        {
            get => SoftwareRender;
            set { Calls.Add("softwareRender:" + value); SoftwareRender = value; }
        }

        public string AiChatMode
        {
            get => AiMode;
            set { Calls.Add("aiMode:" + value); AiMode = value; }
        }

        public string AgentEngine
        {
            get => AgentEngineId;
            set { Calls.Add("agentEngine:" + value); AgentEngineId = value; }
        }

        public string Language
        {
            get => Lang;
            set { Calls.Add("language:" + value); Lang = value; }
        }

        public bool FloatingContextEnabled
        {
            get => Floating;
            set { Calls.Add("floating:" + value); Floating = value; }
        }

        public void Save() => Calls.Add("save");

        public bool IsVirtualDesktopAvailable => VdAvailable;

        public Guid CurrentDesktopId => CurrentDesktop;

        public IReadOnlyList<DesktopOption> Desktops => DesktopList;

        public IReadOnlyList<MonitorDockState> LoadMonitors()
        {
            Calls.Add("loadMonitors");
            return Monitors;
        }

        public void ApplyLayout(int monitorIndex, string layout) => Calls.Add($"layout:{monitorIndex}:{layout}");

        public void ApplyPanelWidth(int monitorIndex, bool left, int width) => Calls.Add($"width:{monitorIndex}:{left}:{width}");

        public void ApplyHoverEnabled(int monitorIndex, bool left, bool enabled) => Calls.Add($"hover:{monitorIndex}:{left}:{enabled}");

        public void ApplyHoverWidth(int monitorIndex, bool left, int width) => Calls.Add($"hoverWidth:{monitorIndex}:{left}:{width}");

        public string McpStatusText() => McpStatus;

        public Task<(bool ok, string msg)> DownloadMcpPresetAsync()
        {
            Calls.Add("downloadMcp");
            return Task.FromResult(DownloadResult);
        }

        public void ApplyLanguage(string tag) => Calls.Add("applyLanguage:" + tag);

        public void NotifyFloatingContextChanged(bool enabled) => Calls.Add("notifyFloating:" + enabled);

        /// <summary>加入一台虚拟桌面</summary>
        public void AddDesktop(string name)
        {
            var id = Guid.NewGuid();
            DesktopList.Add(new DesktopOption(id, name));
        }
    }

    private sealed class Fixture
    {
        public SpySeam Seam { get; } = new();
        public List<(string Msg, string Title)> Alerts { get; } = new();
        public int AppearanceRefreshes { get; private set; }

        public GeneralSettingsViewModel Build()
        {
            var vm = new GeneralSettingsViewModel(Seam)
            {
                Alert = (msg, title, warn) => Alerts.Add((msg, title)),
                RefreshAppearanceThemes = () => AppearanceRefreshes++,
            };
            vm.Load();
            return vm;
        }
    }

    private static MonitorDockState Monitor(int index, string layout = "none", bool primary = true,
        int leftWidth = 105, int rightWidth = 105, bool leftHover = true, bool rightHover = false,
        int leftHoverWidth = 200, int rightHoverWidth = 200)
        => new(index, primary, 1920, 1080, layout, leftWidth, rightWidth, leftHoverWidth, rightHoverWidth, leftHover, rightHover);

    [Fact]
    public void 构造_按设置填充各控件()
    {
        var f = new Fixture();
        f.Seam.Lang = "en";
        f.Seam.AiMode = "client";
        f.Seam.SoftwareRender = true;
        f.Seam.Floating = true;
        f.Seam.Monitors.Add(Monitor(0));

        var vm = f.Build();

        Assert.Equal(3, vm.LanguageIndex);          // auto / zh-CN / zh-TW / en
        Assert.Equal(0, vm.AiModeIndex);            // client
        Assert.True(vm.SoftwareRenderOn);
        Assert.True(vm.FloatingContextOn);
        Assert.False(vm.PerVirtualDesktopOn);
        Assert.Single(vm.Monitors);
        Assert.Equal("状态文本", vm.McpStatusText);
        Assert.Equal(T("settings.downloadUpdate"), vm.DownloadMcpButtonText);
    }

    [Fact]
    public void 语言切换_落盘应用语言并重建外观主题下拉()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.LanguageIndex = 1;                        // zh-CN

        Assert.Contains("language:zh-CN", f.Seam.Calls);
        Assert.Contains("save", f.Seam.Calls);
        Assert.Contains("applyLanguage:zh-CN", f.Seam.Calls);
        Assert.Equal(1, f.AppearanceRefreshes);
    }

    [Fact]
    public void 语言切换_同值不重复写入()
    {
        var f = new Fixture();
        f.Seam.Lang = "en";
        var vm = f.Build();

        vm.LanguageIndex = 3;                        // 仍是 en

        Assert.DoesNotContain("applyLanguage:en", f.Seam.Calls);
        Assert.Equal(0, f.AppearanceRefreshes);
    }

    [Fact]
    public void AI模式切换_落盘()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.AiModeIndex = 2;                          // auto（初始已是 web，需换成不同值才会写）

        Assert.Contains("aiMode:auto", f.Seam.Calls);
        Assert.Contains("save", f.Seam.Calls);
    }

    [Fact]
    public void AI模式_三个内置项()
    {
        var f = new Fixture();
        var vm = f.Build();

        Assert.Equal(new[] { "client", "web", "auto" }, vm.AiModeOptions.Select(o => o.Tag).ToArray());
    }

    [Fact]
    public void 虚拟桌面开关_不可用时拦回并提示()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.PerVirtualDesktopOn = true;

        Assert.False(vm.PerVirtualDesktopOn);
        Assert.Contains((T("settings.virtualDesktopUnsupported"), T("common.notice")), f.Alerts);
        Assert.DoesNotContain("perDesktop:True", f.Seam.Calls);
    }

    [Fact]
    public void 虚拟桌面开关_可用时启用并加载桌面()
    {
        var f = new Fixture();
        f.Seam.VdAvailable = true;
        f.Seam.AddDesktop("桌面一");
        f.Seam.AddDesktop("桌面二");
        f.Seam.CurrentDesktop = f.Seam.DesktopList[1].Id;
        f.Seam.Monitors.Add(Monitor(0));
        var vm = f.Build();

        vm.PerVirtualDesktopOn = true;

        Assert.True(vm.PerVirtualDesktopOn);
        Assert.True(vm.DesktopSelectorVisible);
        Assert.Equal(2, vm.DesktopOptions.Count);
        Assert.Equal(1, vm.DesktopIndex);            // 选中当前桌面
    }

    [Fact]
    public void 虚拟桌面开关_关闭时隐藏选择器并重载卡片()
    {
        var f = new Fixture();
        f.Seam.VdAvailable = true;
        f.Seam.AddDesktop("桌面一");
        f.Seam.AddDesktop("桌面二");
        f.Seam.Monitors.Add(Monitor(0));
        var vm = f.Build();
        vm.PerVirtualDesktopOn = true;
        int before = f.Seam.Calls.Count(c => c == "loadMonitors");

        vm.PerVirtualDesktopOn = false;

        Assert.False(vm.DesktopSelectorVisible);
        Assert.True(f.Seam.Calls.Count(c => c == "loadMonitors") > before);
    }

    [Fact]
    public void 桌面切换_重载卡片()
    {
        var f = new Fixture();
        f.Seam.VdAvailable = true;
        f.Seam.AddDesktop("桌面一");
        f.Seam.AddDesktop("桌面二");
        f.Seam.Monitors.Add(Monitor(0));
        var vm = f.Build();
        vm.PerVirtualDesktopOn = true;
        int before = f.Seam.Calls.Count(c => c == "loadMonitors");

        vm.DesktopIndex = 1;

        Assert.True(f.Seam.Calls.Count(c => c == "loadMonitors") > before);
    }

    [Fact]
    public void 软件渲染开关_切换提示()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.SoftwareRenderOn = true;
        Assert.Contains("softwareRender:True", f.Seam.Calls);
        Assert.Contains((T("settings.softwareRenderingEnabled"), T("common.notice")), f.Alerts);

        vm.SoftwareRenderOn = false;
        Assert.Contains((T("settings.softwareRenderingDisabled"), T("common.notice")), f.Alerts);
    }

    [Fact]
    public void 悬浮提示开关_通知主窗口()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.FloatingContextOn = true;

        Assert.Contains("floating:True", f.Seam.Calls);
        Assert.Contains("notifyFloating:True", f.Seam.Calls);
    }

    [Fact]
    public void 停靠卡片_单显示器隐藏标题_多显示器显示()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0));
        var single = f.Build();
        Assert.False(single.Monitors[0].HeaderVisible);

        var f2 = new Fixture();
        f2.Seam.Monitors.Add(Monitor(0));
        f2.Seam.Monitors.Add(Monitor(1, primary: false));
        var multi = f2.Build();
        Assert.True(multi.Monitors[0].HeaderVisible);
        Assert.Contains("1", multi.Monitors[0].HeaderText);          // 「显示器 1 …」
        Assert.Contains("1920×1080", multi.Monitors[1].HeaderText);
    }

    [Fact]
    public void 停靠布局_切换写入并按布局显隐左右子块()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0));
        var vm = f.Build();
        var card = vm.Monitors[0];
        Assert.False(card.LeftVisible);
        Assert.False(card.RightVisible);

        card.LayoutIndex = 3;                        // 双侧

        Assert.Contains("layout:0:both", f.Seam.Calls);
        Assert.True(card.LeftVisible);
        Assert.True(card.RightVisible);

        card.LayoutIndex = 1;                        // 仅左
        Assert.Contains("layout:0:left", f.Seam.Calls);
        Assert.True(card.LeftVisible);
        Assert.False(card.RightVisible);
    }

    [Fact]
    public void 侧栏宽度_零宽合法提交非法回退()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0, leftWidth: 120));
        var vm = f.Build();
        var left = vm.Monitors[0].Left;
        Assert.Equal("120", left.WidthText);

        left.WidthText = " 150 ";
        left.ApplyWidth();
        Assert.Contains("width:0:True:150", f.Seam.Calls);

        left.WidthText = "0";
        left.ApplyWidth();
        Assert.Contains("width:0:True:0", f.Seam.Calls);
        Assert.Equal("0", left.WidthText);

        left.WidthText = "-1";                       // 低于下限
        left.ApplyWidth();
        Assert.Equal("120", left.WidthText);

        left.WidthText = "501";                      // 高于上限
        left.ApplyWidth();
        Assert.Equal("120", left.WidthText);

        left.WidthText = "abc";
        left.ApplyWidth();
        Assert.Equal("120", left.WidthText);

        var right = vm.Monitors[0].Right;
        right.WidthText = "0";
        right.ApplyWidth();
        Assert.Contains("width:0:False:0", f.Seam.Calls);
    }

    [Fact]
    public void 自动隐藏开关_勾选写零取消写恢复宽度()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0, leftWidth: 120));
        var vm = f.Build();
        var left = vm.Monitors[0].Left;
        Assert.False(left.AutoHideOn);

        left.AutoHideOn = true;
        Assert.Contains("width:0:True:0", f.Seam.Calls);
        Assert.Equal("0", left.WidthText);
        Assert.True(left.AutoHideOn);

        left.AutoHideOn = false;
        Assert.Contains($"width:0:True:{DockSideViewModel.AutoHideRestoreWidth}", f.Seam.Calls);
        Assert.Equal("100", left.WidthText);
        Assert.False(left.AutoHideOn);
    }

    [Fact]
    public void 自动隐藏开关_由宽度推导与输入框同步()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0, leftWidth: 0, rightWidth: 80));
        var vm = f.Build();
        Assert.True(vm.Monitors[0].Left.AutoHideOn);        // 存量零宽 = 已自动隐藏
        Assert.False(vm.Monitors[0].Right.AutoHideOn);

        var right = vm.Monitors[0].Right;
        right.WidthText = "0";                              // 手输 0 尚未提交，开关跟随
        Assert.True(right.AutoHideOn);

        right.WidthText = "abc";                            // 非法提交回退当前值
        right.ApplyWidth();
        Assert.Equal("80", right.WidthText);
        Assert.False(right.AutoHideOn);
    }

    [Fact]
    public void 自动隐藏开关_左右独立且已隐藏时不重复写入()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0, leftWidth: 120, rightWidth: 130));
        var vm = f.Build();

        vm.Monitors[0].Left.AutoHideOn = true;
        Assert.Contains("width:0:True:0", f.Seam.Calls);
        Assert.DoesNotContain("width:0:False:0", f.Seam.Calls);

        vm.Monitors[0].Right.WidthText = "0";               // 宽度已是 0，再勾一次不写盘
        vm.Monitors[0].Right.AutoHideOn = true;
        Assert.DoesNotContain("width:0:False:0", f.Seam.Calls);
        Assert.Equal("0", vm.Monitors[0].Right.WidthText);
    }

    [Fact]
    public void 浮动开关与浮动宽度_写设置并联动显隐()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0, leftHover: true, leftHoverWidth: 220));
        var vm = f.Build();
        var left = vm.Monitors[0].Left;
        Assert.True(left.HoverOn);
        Assert.True(left.HoverWidthVisible);
        Assert.Equal("220", left.HoverWidthText);

        left.HoverOn = false;
        Assert.Contains("hover:0:True:False", f.Seam.Calls);
        Assert.False(left.HoverWidthVisible);

        left.HoverWidthText = "260";
        left.ApplyHoverWidth();
        Assert.Contains("hoverWidth:0:True:260", f.Seam.Calls);

        left.HoverWidthText = "50";                  // 低于下限
        left.ApplyHoverWidth();
        Assert.Equal("220", left.HoverWidthText);
    }

    [Fact]
    public async Task MCP下载_成功与失败各自提示且按钮恢复()
    {
        var f = new Fixture();
        var vm = f.Build();

        f.Seam.DownloadResult = (true, "下载完成");
        await vm.DownloadMcpAsync();
        Assert.Contains(("下载完成", T("system.mcpToolConfig")), f.Alerts);
        Assert.True(vm.DownloadMcpEnabled);
        Assert.Equal(T("settings.downloadUpdate"), vm.DownloadMcpButtonText);

        f.Seam.DownloadResult = (false, "服务器忙");
        await vm.DownloadMcpAsync();
        Assert.Contains(("服务器忙", T("system.mcpToolConfig")), f.Alerts);
        Assert.True(vm.DownloadMcpEnabled);
    }

    [Fact]
    public void 再次进页面_重读设置与卡片()
    {
        var f = new Fixture();
        f.Seam.Monitors.Add(Monitor(0));
        var vm = f.Build();
        f.Seam.McpStatus = "新状态";
        f.Seam.SoftwareRender = true;

        vm.OnPageShown();

        Assert.Equal("新状态", vm.McpStatusText);
        Assert.True(vm.SoftwareRenderOn);
    }
}
