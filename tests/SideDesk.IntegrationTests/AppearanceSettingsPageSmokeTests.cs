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

namespace SideDesk.IntegrationTests;

/// <summary>
/// 外观页的加载冒烟（[UI-2] #72 Stage 4d 第十批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 两个 ComboBox 的绑定（主题模式绑 SelectedIndex、配色主题绑 ItemsSource + SelectedIndex）；
/// ② 三条数值输入的「回车 KeyBinding + 失焦 code-behind」提交路径（两个色框的 CommandParameter 分别是
/// share / team）；③ 色板是 XAML 的 ItemsControl + Border + MouseBinding（不再是代码建控件）。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class AppearanceSettingsPageSmokeTests
{
    /// <summary>在自建 STA 线程上跑完整个测试体（建元素 + 断言都在同一线程）</summary>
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

    /// <summary>按 App.xaml 的顺序合并主题词典（幂等：同进程内多个用例只合一次）</summary>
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

    /// <summary>让视觉树成形（脱离窗口也能 Measure/Arrange，模板与容器在此时生成）</summary>
    private static void Realize(FrameworkElement element)
    {
        element.Measure(new Size(1200, 2000));
        element.Arrange(new Rect(0, 0, 1200, 2000));
        element.UpdateLayout();
    }

    /// <summary>深度优先收集全部指定类型的元素（视觉树；已 Realize）</summary>
    private static List<T> Collect<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        if (root is T hit) found.Add(hit);
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++) found.AddRange(Collect<T>(VisualTreeHelper.GetChild(root, i)));
        return found;
    }

    /// <summary>把模板挂到与真实宿主一致的树上（页面 VM 挂在 UserControl 上，模板里的祖先绑定靠它解析）</summary>
    private static UserControl HostOf(System.Windows.DataTemplate template, object dataContext, params object[] items)
        => new() { DataContext = dataContext, Content = new ItemsControl { ItemsSource = items, ItemTemplate = template } };

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    [Fact]
    public void 外观页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AppearanceSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.PickSwatchCommand);
            Assert.NotNull(page.ViewModel.ApplyBgOpacityCommand);
            Assert.NotNull(page.ViewModel.ApplyCardFontSizeCommand);
            Assert.NotNull(page.ViewModel.ApplyBorderColorCommand);
        });
    }

    [Fact]
    public void 两个下拉框_绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AppearanceSettingsPage();
            Realize(page);

            var combos = Collect<ComboBox>(page);
            Assert.Equal(2, combos.Count);

            // 主题模式：绑 SelectedIndex（索引 ↔ Dark/Light/System 由 VM 映射）
            var modeBinding = BindingOperations.GetBinding(combos[0], Selector.SelectedIndexProperty);
            Assert.NotNull(modeBinding);
            Assert.Equal(BindingMode.TwoWay, modeBinding!.Mode);
            Assert.Equal(nameof(AppearanceSettingsViewModel.ThemeModeIndex), modeBinding.Path.Path);

            // 配色主题：ItemsSource 绑选项列表 + SelectedIndex 绑选中项
            Assert.Equal(nameof(AppearanceSettingsViewModel.ThemeOptions),
                PathOf(combos[1], ItemsControl.ItemsSourceProperty));
            var themeBinding = BindingOperations.GetBinding(combos[1], Selector.SelectedIndexProperty);
            Assert.NotNull(themeBinding);
            Assert.Equal(nameof(AppearanceSettingsViewModel.SelectedThemeIndex), themeBinding!.Path.Path);
        });
    }

    [Fact]
    public void 三条数值输入_回车命令与文本绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AppearanceSettingsPage();
            Realize(page);

            var boxes = Collect<TextBox>(page);
            Assert.Equal(4, boxes.Count);   // 透明度 / 分享色 / 团队色 / 卡片字号

            var opacity = boxes.Single(b => PathOf(b, TextBox.TextProperty) == nameof(AppearanceSettingsViewModel.BgOpacityText));
            Assert.Same(page.ViewModel.ApplyBgOpacityCommand, opacity.InputBindings.OfType<KeyBinding>().Single().Command);

            var fontSize = boxes.Single(b => PathOf(b, TextBox.TextProperty) == nameof(AppearanceSettingsViewModel.CardFontSizeText));
            Assert.Same(page.ViewModel.ApplyCardFontSizeCommand, fontSize.InputBindings.OfType<KeyBinding>().Single().Command);

            var share = boxes.Single(b => PathOf(b, TextBox.TextProperty) == nameof(AppearanceSettingsViewModel.ShareColorText));
            var shareKey = share.InputBindings.OfType<KeyBinding>().Single();
            Assert.Same(page.ViewModel.ApplyBorderColorCommand, shareKey.Command);
            Assert.Equal("share", shareKey.CommandParameter);

            var team = boxes.Single(b => PathOf(b, TextBox.TextProperty) == nameof(AppearanceSettingsViewModel.TeamColorText));
            var teamKey = team.InputBindings.OfType<KeyBinding>().Single();
            Assert.Same(page.ViewModel.ApplyBorderColorCommand, teamKey.Command);
            Assert.Equal("team", teamKey.CommandParameter);
        });
    }

    [Fact]
    public void 色板模板_点击走MouseBinding命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AppearanceSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["SwatchTemplate"]!;
            var swatch = new BorderSwatchViewModel("#A855F7", isShare: true);
            var host = HostOf(template, page.ViewModel, swatch);
            Realize(host);

            var border = Collect<Border>(host).Single(b => b.InputBindings.OfType<MouseBinding>().Any());
            var binding = border.InputBindings.OfType<MouseBinding>().Single();
            Assert.Same(page.ViewModel.PickSwatchCommand, binding.Command);
            Assert.Same(swatch, binding.CommandParameter);
        });
    }

    [Fact]
    public void 两个开关_双向绑定()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AppearanceSettingsPage();
            Realize(page);

            var toggles = Collect<CheckBox>(page);
            Assert.Equal(2, toggles.Count);
            var paths = toggles
                .Select(t => BindingOperations.GetBinding(t, ToggleButton.IsCheckedProperty))
                .ToList();
            Assert.All(paths, b => Assert.NotNull(b));
            Assert.All(paths, b => Assert.Equal(BindingMode.TwoWay, b!.Mode));
            Assert.Contains(nameof(AppearanceSettingsViewModel.HideModuleTitle), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(AppearanceSettingsViewModel.ShowNotificationStrip), paths.Select(b => b!.Path.Path));
        });
    }
}
