using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;
using SideDesk.Services;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 通用页的加载冒烟（[UI-2] #72 Stage 4d 第十三批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 语言与 AI 模式两个下拉的绑定；② 三个开关的双向绑定；③ 桌面选择器的显隐触发器；
/// ④ MCP 下载按钮的命令 / 可用性 / 文案绑定；⑤ 停靠卡片从「代码逐个 new」改为 ItemsControl + DataTemplate
/// 后，卡片与侧栏块的绑定（布局下拉、左右子块内容、宽度输入的回车命令与浮动开关）。
/// 断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class GeneralSettingsPageSmokeTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    private static void EnsureThemeResources()
    {
        if (Application.Current is null) _ = new SideDesk.App();
        var merged = Application.Current!.Resources.MergedDictionaries;
        if (merged.Count > 0) return;
        foreach (var name in new[] { "Converters", "Typography", "Controls", "Styles", "DarkTheme" })
        {
            merged.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/SideDesk;component/Themes/{name}.xaml", UriKind.Absolute),
            });
        }
    }

    private static void Realize(FrameworkElement element)
    {
        element.Measure(new Size(1200, 2000));
        element.Arrange(new Rect(0, 0, 1200, 2000));
        element.UpdateLayout();
    }

    private static List<T> Collect<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        if (root is T hit) found.Add(hit);
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++) found.AddRange(Collect<T>(VisualTreeHelper.GetChild(root, i)));
        return found;
    }

    private static UserControl HostOf(System.Windows.DataTemplate template, object dataContext, params object[] items)
        => new() { DataContext = dataContext, Content = new ItemsControl { ItemsSource = items, ItemTemplate = template } };

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    private static MonitorDockState Monitor(int index, string layout = "none", bool primary = true)
        => new(index, primary, 1920, 1080, layout, 105, 105, 200, 200, true, false);

    [Fact]
    public void 通用页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotEmpty(page.ViewModel.LanguageOptions);
            Assert.NotEmpty(page.ViewModel.AiModeOptions);
            Assert.NotNull(page.ViewModel.DownloadMcpCommand);
        });
    }

    [Fact]
    public void 语言与AI两个下拉_绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            Realize(page);

            var combos = Collect<ComboBox>(page)
                .Where(c => PathOf(c, ItemsControl.ItemsSourceProperty) is nameof(GeneralSettingsViewModel.LanguageOptions) or nameof(GeneralSettingsViewModel.AiModeOptions))
                .ToList();
            Assert.Equal(2, combos.Count);

            var lang = combos.Single(c => PathOf(c, ItemsControl.ItemsSourceProperty) == nameof(GeneralSettingsViewModel.LanguageOptions));
            Assert.Equal(nameof(GeneralSettingsViewModel.LanguageIndex), PathOf(lang, Selector.SelectedIndexProperty));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(lang, Selector.SelectedIndexProperty)!.Mode);

            var ai = combos.Single(c => PathOf(c, ItemsControl.ItemsSourceProperty) == nameof(GeneralSettingsViewModel.AiModeOptions));
            Assert.Equal(nameof(GeneralSettingsViewModel.AiModeIndex), PathOf(ai, Selector.SelectedIndexProperty));
        });
    }

    [Fact]
    public void 三个开关_双向绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            Realize(page);

            var checks = Collect<CheckBox>(page)
                .Select(c => (Box: c, Path: PathOf(c, ToggleButton.IsCheckedProperty)))
                .Where(t => t.Path is nameof(GeneralSettingsViewModel.PerVirtualDesktopOn)
                    or nameof(GeneralSettingsViewModel.SoftwareRenderOn)
                    or nameof(GeneralSettingsViewModel.FloatingContextOn))
                .ToList();
            Assert.Equal(3, checks.Count);
            Assert.All(checks, t =>
                Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(t.Box, ToggleButton.IsCheckedProperty)!.Mode));
        });
    }

    [Fact]
    public void 桌面选择器_由触发器控制显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            Realize(page);

            var host = Collect<StackPanel>(page)
                .Single(p => p.Style?.Triggers.OfType<System.Windows.DataTrigger>()
                    .Any(t => t.Binding is Binding b && b.Path.Path == nameof(GeneralSettingsViewModel.DesktopSelectorVisible)) == true);
            Assert.Equal(Visibility.Collapsed, host.Visibility);   // 默认未开启每桌面独立配置

            var combo = Collect<ComboBox>(host).Single();
            Assert.Equal(nameof(GeneralSettingsViewModel.DesktopOptions), PathOf(combo, ItemsControl.ItemsSourceProperty));
            Assert.Equal(nameof(GeneralSettingsViewModel.DesktopIndex), PathOf(combo, Selector.SelectedIndexProperty));
        });
    }

    [Fact]
    public void MCP下载按钮_命令与文案绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            Realize(page);

            var btn = Collect<Button>(page)
                .Single(b => PathOf(b, Button.CommandProperty) == nameof(GeneralSettingsViewModel.DownloadMcpCommand));
            Assert.Equal(nameof(GeneralSettingsViewModel.DownloadMcpEnabled), PathOf(btn, UIElement.IsEnabledProperty));

            var status = Collect<TextBlock>(page)
                .Single(t => PathOf(t, TextBlock.TextProperty) == nameof(GeneralSettingsViewModel.McpStatusText));
            Assert.NotNull(status);
        });
    }

    [Fact]
    public void 停靠卡片模板_布局下拉与左右子块绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            Realize(page);

            var list = Collect<ItemsControl>(page)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(GeneralSettingsViewModel.Monitors));
            Assert.NotNull(list.ItemTemplate);

            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, page.ViewModel, Monitor(0, "both"));
            Realize(host);

            // 布局下拉：4 项（不停靠 / 左 / 右 / 双侧），索引双向绑定
            var combo = Collect<ComboBox>(host).Single(c => PathOf(c, Selector.SelectedIndexProperty) == nameof(MonitorCardViewModel.LayoutIndex));
            Assert.Equal(4, combo.Items.Count);

            // 左右子块：ContentControl 的 Content 绑到行 VM 的 Left / Right
            var contents = Collect<ContentControl>(host)
                .Select(c => PathOf(c, ContentControl.ContentProperty))
                .ToList();
            Assert.Contains(nameof(MonitorCardViewModel.Left), contents);
            Assert.Contains(nameof(MonitorCardViewModel.Right), contents);
        });
    }

    [Fact]
    public void 侧栏块模板_自动隐藏与宽度输入与浮动开关绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            var template = (System.Windows.DataTemplate)page.FindResource("DockSideTemplate")!;
            var side = new DockSideViewModel(new MonitorCardViewModel(Monitor(0, "left"), false, page.ViewModel), true, "左侧栏");
            var host = HostOf(template, side, side);
            Realize(host);

            var box = Collect<TextBox>(host)
                .Single(t => PathOf(t, TextBox.TextProperty) == nameof(DockSideViewModel.WidthText));
            Assert.Same(side.ApplyWidthCommand, box.InputBindings.OfType<KeyBinding>().Single().Command);
            var widthBinding = BindingOperations.GetBinding(box, TextBox.TextProperty)!;
            Assert.Equal(BindingMode.TwoWay, widthBinding.Mode);
            Assert.Equal(UpdateSourceTrigger.PropertyChanged, widthBinding.UpdateSourceTrigger);
            box.Text = "0";
            Assert.Equal("0", side.WidthText);

            var hoverBox = Collect<TextBox>(host)
                .Single(t => PathOf(t, TextBox.TextProperty) == nameof(DockSideViewModel.HoverWidthText));
            var hoverBinding = BindingOperations.GetBinding(hoverBox, TextBox.TextProperty)!;
            Assert.Equal(UpdateSourceTrigger.PropertyChanged, hoverBinding.UpdateSourceTrigger);
            hoverBox.Text = "260";
            Assert.Equal("260", side.HoverWidthText);

            var toggle = Collect<CheckBox>(host)
                .Single(c => PathOf(c, ToggleButton.IsCheckedProperty) == nameof(DockSideViewModel.HoverOn));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(toggle, ToggleButton.IsCheckedProperty)!.Mode);

            // 自动隐藏开关（#458）：与标题同行、双向绑到推导属性
            var autoHide = Collect<CheckBox>(host)
                .Single(c => PathOf(c, ToggleButton.IsCheckedProperty) == nameof(DockSideViewModel.AutoHideOn));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(autoHide, ToggleButton.IsCheckedProperty)!.Mode);
            Assert.Equal(2, Collect<CheckBox>(host).Count);
        });
    }

    [Fact]
    public void 单显示器时_卡片标题不显示()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new GeneralSettingsPage();
            var template = (System.Windows.DataTemplate)page.FindResource("MonitorCardTemplate")!;
            var host = HostOf(template, page.ViewModel, new MonitorCardViewModel(Monitor(0, primary: true), showHeader: false, page.ViewModel));
            Realize(host);

            var header = Collect<TextBlock>(host)
                .Single(t => PathOf(t, TextBlock.TextProperty) == nameof(MonitorCardViewModel.HeaderText));
            Assert.Equal(Visibility.Collapsed, header.Visibility);      // HeaderVisible=false
        });
    }
}
