using System;
using System.Collections.Generic;
using SideDesk.Framework;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AppearanceSettingsViewModel 与 BorderSwatchViewModel 单测（[UI-2] #72 Stage 4d 第十批）：
/// 设置-外观页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这些控件的处理器散在 <c>SettingsWindow.xaml.cs</c> 的主题区，初值写在跨全页的
/// <c>LoadCurrentSettings()</c> 里，色板靠命令式建 Border、边框色靠 <c>BrushConverter</c> 校验，零测试覆盖。
/// 现在设置与主题管理器经 <see cref="IAppearanceSeam"/> 注入替身，三个宿主动作与颜色校验经属性注入，
/// 完全脱离 WPF 与磁盘。测试宿主无语言词典，<c>Lang.T</c> 回退返回键本身。
/// </para>
/// </summary>
public class AppearanceSettingsViewModelTests
{
    /// <summary>外观页宿主替身：内存设置 + 调用记录</summary>
    private sealed class SpySeam : IAppearanceSeam
    {
        public string Mode { get; set; } = "Dark";

        public string Theme { get; set; } = "";

        public List<(string Name, string FileName)> Themes { get; } = new();

        public bool ApplyThemeResult { get; set; } = true;

        public double Opacity { get; set; } = 100;

        public double FontSize { get; set; } = 13;

        public bool HideTitle { get; set; }

        public bool NotificationStrip { get; set; } = true;

        public string ShareColor { get; set; } = "#A855F7";

        public string TeamColor { get; set; } = "#3B82F6";

        public List<string> Calls { get; } = new();

        public List<string?> AppliedThemes { get; } = new();

        public string ThemeMode
        {
            get => Mode;
            set { Calls.Add("mode:" + value); Mode = value; }
        }

        public string CurrentTheme
        {
            get => Theme;
            set { Calls.Add("theme:" + value); Theme = value; }
        }

        public IReadOnlyList<(string Name, string FileName)> LoadThemes() => Themes;

        public bool ApplyCustomTheme(string? name)
        {
            Calls.Add("apply:" + (name ?? "<默认>"));
            AppliedThemes.Add(name);
            return name == null || ApplyThemeResult;
        }

        public double BackgroundOpacity
        {
            get => Opacity;
            set { Calls.Add("opacity:" + value); Opacity = value; }
        }

        public double CardFontSize
        {
            get => FontSize;
            set { Calls.Add("fontSize:" + value); FontSize = value; }
        }

        public bool HideModuleTitle
        {
            get => HideTitle;
            set { Calls.Add("hideTitle:" + value); HideTitle = value; }
        }

        public bool ShowNotificationStrip
        {
            get => NotificationStrip;
            set { Calls.Add("strip:" + value); NotificationStrip = value; }
        }

        public string ShareBorderColor
        {
            get => ShareColor;
            set { Calls.Add("share:" + value); ShareColor = value; }
        }

        public string TeamBorderColor
        {
            get => TeamColor;
            set { Calls.Add("team:" + value); TeamColor = value; }
        }
    }

    private sealed class Fixture
    {
        public SpySeam Seam { get; } = new();

        public bool Chinese { get; set; } = true;

        public int HostPanelRefreshes { get; private set; }

        public int StripApplies { get; private set; }

        public int OpacityApplies { get; private set; }

        public AppearanceSettingsViewModel Build()
        {
            var vm = new AppearanceSettingsViewModel(Seam, () => Chinese)
            {
                RefreshHostPanels = () => HostPanelRefreshes++,
                ApplyNotificationStrip = () => StripApplies++,
                ApplyPanelBackgroundOpacity = () => OpacityApplies++,
            };
            return vm;
        }
    }

    [Fact]
    public void 构造时_读入设置与色板_且不落盘()
    {
        var f = new Fixture();
        f.Seam.Mode = "System";
        f.Seam.Opacity = 85;
        f.Seam.FontSize = 15;
        f.Seam.HideTitle = true;
        f.Seam.NotificationStrip = false;
        f.Seam.Themes.Add(("AuroraDream_Purple", "AuroraDream_Purple"));

        var vm = f.Build();

        Assert.Equal(2, vm.ThemeModeIndex);                       // System → 索引 2
        Assert.Equal("85", vm.BgOpacityText);
        Assert.Equal("15", vm.CardFontSizeText);
        Assert.True(vm.HideModuleTitle);
        Assert.False(vm.ShowNotificationStrip);
        Assert.Equal("#A855F7", vm.ShareColorText);
        Assert.Equal("#3B82F6", vm.TeamColorText);
        Assert.Equal(2, vm.ThemeOptions.Count);                   // 默认 + 1 个自定义主题
        Assert.Equal(8, vm.ShareSwatches.Count);
        Assert.Equal(8, vm.TeamSwatches.Count);
        Assert.True(vm.ShareSwatches[0].IsSelected);              // 当前色高亮
        Assert.True(vm.TeamSwatches[1].IsSelected);
        Assert.Empty(f.Seam.Calls);                               // 加载不落盘
    }

    [Fact]
    public void 主题模式_切换写回()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ThemeModeIndex = 1;

        Assert.Contains("mode:Light", f.Seam.Calls);
    }

    [Fact]
    public void 配色主题_按保存名还原选中项()
    {
        var f = new Fixture();
        f.Seam.Themes.Add(("极光之梦·紫", "AuroraDream_Purple"));
        f.Seam.Themes.Add(("赛博蓝·霓虹", "CyberBlue_Neon"));
        f.Seam.Theme = "CyberBlue_Neon";

        var vm = f.Build();

        Assert.Equal(2, vm.SelectedThemeIndex);                   // 默认 + 第 2 个
        Assert.Empty(f.Seam.AppliedThemes);                       // 还原选中不触发应用
    }

    [Fact]
    public void 配色主题_显示名按当前语言()
    {
        var f = new Fixture { Chinese = true };
        f.Seam.Themes.Add(("Aurora Dream", "AuroraDream_Purple"));
        var vmZh = f.Build();
        Assert.Equal("极光之梦·紫", vmZh.ThemeOptions[1]);

        var f2 = new Fixture { Chinese = false };
        f2.Seam.Themes.Add(("Aurora Dream", "AuroraDream_Purple"));
        var vmEn = f2.Build();
        Assert.Equal("Aurora Dream", vmEn.ThemeOptions[1]);
    }

    [Fact]
    public void 配色主题_切换时应用或清除()
    {
        var f = new Fixture();
        f.Seam.Themes.Add(("Aurora Dream", "AuroraDream_Purple"));
        var vm = f.Build();

        vm.SelectedThemeIndex = 1;
        Assert.Equal(new string?[] { "Aurora Dream" }, f.Seam.AppliedThemes);

        vm.SelectedThemeIndex = 0;
        Assert.Equal(new string?[] { "Aurora Dream", null }, f.Seam.AppliedThemes);
    }

    [Fact]
    public void 重建配色主题下拉_保持当前选中项()
    {
        var f = new Fixture();
        f.Seam.Themes.Add(("A", "A"));
        f.Seam.Themes.Add(("B", "B"));
        var vm = f.Build();
        vm.SelectedThemeIndex = 2;

        vm.ReloadCustomThemes();

        Assert.Equal(3, vm.ThemeOptions.Count);
        Assert.Equal(2, vm.SelectedThemeIndex);
        Assert.Equal(new[] { "apply:B" }, f.Seam.Calls);           // 只有此前显式切换那一次；重建本身不落盘
    }

    [Fact]
    public void 背景透明度_合法值落盘并应用_非法值回退()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.BgOpacityText = " 80 ";
        vm.ApplyBgOpacityCommand.Execute(null);
        Assert.Contains("opacity:80", f.Seam.Calls);
        Assert.Equal(1, f.OpacityApplies);

        vm.BgOpacityText = "120";
        vm.ApplyBgOpacity();
        Assert.Equal("80", vm.BgOpacityText);
        Assert.Equal(1, f.OpacityApplies);

        vm.BgOpacityText = "abc";
        vm.ApplyBgOpacity();
        Assert.Equal("80", vm.BgOpacityText);
    }

    [Fact]
    public void 卡片字号_合法值落盘并刷新宿主_非法值回退()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.CardFontSizeText = "18";
        vm.ApplyCardFontSizeCommand.Execute(null);
        Assert.Contains("fontSize:18", f.Seam.Calls);
        Assert.Equal(1, f.HostPanelRefreshes);

        vm.CardFontSizeText = "30";
        vm.ApplyCardFontSize();
        Assert.Equal("18", vm.CardFontSizeText);
        Assert.Equal(1, f.HostPanelRefreshes);
    }

    [Fact]
    public void 两个开关_写设置并触发各自钩子()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.HideModuleTitle = true;
        vm.ShowNotificationStrip = false;

        Assert.Contains("hideTitle:True", f.Seam.Calls);
        Assert.Contains("strip:False", f.Seam.Calls);
        Assert.Equal(1, f.HostPanelRefreshes);
        Assert.Equal(1, f.StripApplies);
    }

    [Fact]
    public void 边框色_合法值写入并高亮色板_非法值回退()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ApplyBorderColor(isShare: true, "#123456");

        Assert.Contains("share:#123456", f.Seam.Calls);
        Assert.Equal("#123456", vm.ShareColorText);
        Assert.DoesNotContain(vm.ShareSwatches, s => s.IsSelected);   // 自定义色不在预设里
        Assert.Equal(1, f.HostPanelRefreshes);

        vm.ApplyBorderColor(isShare: true, "not-a-color");
        Assert.Equal("#123456", vm.ShareColorText);                   // 非法值回退为当前值
        Assert.Equal(1, f.HostPanelRefreshes);
    }

    [Fact]
    public void 色板命令_点击即应用并切换高亮()
    {
        var f = new Fixture();
        var vm = f.Build();
        var swatch = vm.TeamSwatches[3];

        vm.PickSwatchCommand.Execute(swatch);

        Assert.Contains("team:" + swatch.ColorHex, f.Seam.Calls);
        Assert.Equal(swatch.ColorHex, vm.TeamColorText);
        Assert.True(swatch.IsSelected);
        Assert.Single(vm.TeamSwatches, s => s.IsSelected);
        Assert.Equal(1, f.HostPanelRefreshes);
    }

    [Fact]
    public void 再次进页面_按最新设置重读()
    {
        var f = new Fixture();
        var vm = f.Build();
        f.Seam.Mode = "Light";
        f.Seam.Opacity = 60;

        vm.OnPageShown();

        Assert.Equal(1, vm.ThemeModeIndex);
        Assert.Equal("60", vm.BgOpacityText);
        Assert.Empty(f.Seam.Calls);
    }
}
