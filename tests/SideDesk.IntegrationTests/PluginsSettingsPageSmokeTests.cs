using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Services.Plugins;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 插件页的加载冒烟（[UI-2] #72 Stage 4d 第二批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 这里验的是「XAML 真的加载得起来、绑定真的接得上」——StaticResource 找不到、
/// DataTemplate 里祖先绑定写错、只读属性被默认双向绑定，都会在构造或套用时抛出来。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class PluginsSettingsPageSmokeTests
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

    /// <summary>深度优先找第一个指定类型的元素</summary>
    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject
        => Collect<T>(root).FirstOrDefault();

    private static PluginConfig MakeConfig(string id, string icon = "🔌")
        => new()
        {
            Id = id,
            Name = id + "插件",
            Version = "1.0.0",
            Author = "作者",
            Icon = icon,
            Description = "自述",
        };

    [Fact]
    public void 插件页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new PluginsSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);                   // XAML 树真的建出来了
            Assert.NotNull(FindFirst<ItemsControl>(page));  // 插件列表容器在
            Assert.NotNull(page.ViewModel.RefreshCommand);
            Assert.NotNull(page.ViewModel.ImportCommand);
            Assert.NotNull(page.ViewModel.DeleteCommand);
            Assert.NotNull(page.ViewModel.OpenPluginSettingsCommand);
            Assert.NotNull(page.ViewModel.OpenMarketCommand);
            Assert.NotNull(page.ViewModel.OpenModuleAuthCommand);
        });
    }

    [Fact]
    public void 工具栏按钮_全部绑定到页面命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new PluginsSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => b.Command).ToList();

            Assert.Contains(page.ViewModel.RefreshCommand, commands);
            Assert.Contains(page.ViewModel.ImportCommand, commands);
            Assert.Contains(page.ViewModel.OpenModuleAuthCommand, commands);
            Assert.Contains(page.ViewModel.OpenMarketCommand, commands);
        });
    }

    [Fact]
    public void 插件行模板_开关与两个按钮经祖先绑定解析()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new PluginsSettingsPage();
            var template = (DataTemplate)page.Resources["PluginRowTemplate"]!;
            var row = new PluginRowViewModel(MakeConfig("p1"), isEnabled: true, hasSettingsPage: true);

            // DataContext 与真实宿主一致：页面 VM 挂在整棵树上，行模板内的祖先绑定靠它解析
            var host = new Border
            {
                DataContext = page.ViewModel,
                Child = new ItemsControl { ItemsSource = new[] { row }, ItemTemplate = template },
            };
            Realize(host);

            var toggle = FindFirst<CheckBox>(host);
            Assert.NotNull(toggle);
            Assert.True(toggle.IsChecked);

            var buttons = Collect<Button>(host);
            var delete = buttons.Single(b => ReferenceEquals(b.Command, page.ViewModel.DeleteCommand));
            Assert.Same(row, delete.CommandParameter);

            var settings = buttons.Single(b => ReferenceEquals(b.Command, page.ViewModel.OpenPluginSettingsCommand));
            Assert.Same(row, settings.CommandParameter);
            Assert.Equal(Visibility.Visible, settings.Visibility);   // 有设置页才显示

            // 开关是 TwoWay 的唯一理由：取消勾选要能写回行（行是直接构造的，回调未挂，不会碰服务）
            toggle.IsChecked = false;
            Assert.False(row.IsEnabled);
        });
    }

    [Fact]
    public void 无设置页与未启用的行_按钮隐藏_开关不勾()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new PluginsSettingsPage();
            var template = (DataTemplate)page.Resources["PluginRowTemplate"]!;
            var row = new PluginRowViewModel(MakeConfig("p2"), isEnabled: false, hasSettingsPage: false);

            var host = new Border
            {
                DataContext = page.ViewModel,
                Child = new ItemsControl { ItemsSource = new[] { row }, ItemTemplate = template },
            };
            Realize(host);

            var settings = Collect<Button>(host)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.OpenPluginSettingsCommand));
            Assert.Equal(Visibility.Collapsed, settings.Visibility);

            var toggle = FindFirst<CheckBox>(host);
            Assert.NotNull(toggle);
            Assert.False(toggle.IsChecked!.Value);
        });
    }
}
