using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 关于页的加载冒烟（[UI-2] #72 Stage 4d 第四批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 这里验的是「XAML 真的加载得起来、绑定真的接得上」：StaticResource 找不到、只读语义属性被默认双向绑定、
/// DataTemplate/触发器里的路径写错，都会在这一层暴露。构造页面本身也会跑一遍真实的
/// 版本号 / 图标读取默认实现（不联网、不碰更新源），顺带证明那两条路径在宿主里不炸。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class AboutSettingsPageSmokeTests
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

    /// <summary>深度优先收集逻辑树元素（Hyperlink/Run 是内容元素，进不了视觉树）</summary>
    private static List<T> CollectLogical<T>(DependencyObject root) where T : DependencyObject
    {
        var found = new List<T>();
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T hit) found.Add(hit);
            found.AddRange(CollectLogical<T>(child));
        }
        return found;
    }

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    /// <summary>沿视觉树往上找第一个 StackPanel（用于取可见性触发器的宿主）</summary>
    private static StackPanel AncestorPanel(DependencyObject element)
    {
        DependencyObject? p = VisualTreeHelper.GetParent(element);
        while (p != null && p is not StackPanel) p = VisualTreeHelper.GetParent(p);
        Assert.NotNull(p);
        return (StackPanel)p!;
    }

    /// <summary>沿逻辑树往上找第一个 StackPanel（Hyperlink/Run 是内容元素，不在视觉树上）</summary>
    private static StackPanel AncestorPanelLogical(DependencyObject element)
    {
        DependencyObject? p = LogicalTreeHelper.GetParent(element);
        while (p != null && p is not StackPanel) p = LogicalTreeHelper.GetParent(p);
        Assert.NotNull(p);
        return (StackPanel)p!;
    }

    [Fact]
    public void 关于页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AboutSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.CheckUpdateCommand);
            Assert.NotNull(page.ViewModel.ApplyUpdateCommand);
            Assert.NotNull(page.ViewModel.ContactSupportCommand);
            Assert.NotNull(page.ViewModel.OpenCommunityCommand);

            // 构造即跑真实的版本号 / 图标默认实现：读到就显示，读不到也不该抛
            Assert.NotNull(page.ViewModel.StatusText);
        });
    }

    [Fact]
    public void 两个按钮_分别绑定检查更新与应用更新命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AboutSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => b.Command).ToList();
            Assert.Contains(page.ViewModel.CheckUpdateCommand, commands);
            Assert.Contains(page.ViewModel.ApplyUpdateCommand, commands);
        });
    }

    [Fact]
    public void 支持链接_是两个绑到命令的超链接()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AboutSettingsPage();
            Realize(page);

            var links = CollectLogical<Hyperlink>(page);
            Assert.Equal(2, links.Count);
            Assert.Contains("ContactSupportCommand",
                links.Select(l => BindingOperations.GetBinding(l, Hyperlink.CommandProperty)?.Path.Path));
            Assert.Contains("OpenCommunityCommand",
                links.Select(l => BindingOperations.GetBinding(l, Hyperlink.CommandProperty)?.Path.Path));
        });
    }

    [Fact]
    public void 版本与图标与进度_绑定与触发器到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AboutSettingsPage();
            Realize(page);

            var texts = Collect<TextBlock>(page);
            Assert.Contains(texts, t => PathOf(t, TextBlock.TextProperty) == nameof(AboutSettingsViewModel.VersionText));
            Assert.Contains(texts, t => PathOf(t, TextBlock.TextProperty) == nameof(AboutSettingsViewModel.FileVersionText));
            Assert.Contains(texts, t => PathOf(t, TextBlock.TextProperty) == nameof(AboutSettingsViewModel.StatusText));

            // 图标：默认 Collapsed，靠 HasIcon 触发器显示（读不到图标时不占位）
            var icon = Collect<Image>(page).SingleOrDefault(i => PathOf(i, Image.SourceProperty) == nameof(AboutSettingsViewModel.IconSource));
            Assert.NotNull(icon);
            var iconTrigger = icon!.Style.Triggers.OfType<DataTrigger>().Single();
            Assert.Equal(nameof(AboutSettingsViewModel.HasIcon), ((Binding)iconTrigger.Binding).Path.Path);

            // 进度条：值绑 ProgressValue，整块靠 DownloadProgressVisible 显隐
            var bar = Collect<ProgressBar>(page).Single();
            Assert.Equal(nameof(AboutSettingsViewModel.ProgressValue), PathOf(bar, RangeBase.ValueProperty));
            var progressTrigger = AncestorPanel(bar).Style.Triggers.OfType<DataTrigger>().Single();
            Assert.Equal(nameof(AboutSettingsViewModel.DownloadProgressVisible), ((Binding)progressTrigger.Binding).Path.Path);

            // 自动更新开关：双向绑 AutoUpdateEnabled
            var toggle = Collect<CheckBox>(page).Single();
            var toggleBinding = BindingOperations.GetBinding(toggle, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty);
            Assert.NotNull(toggleBinding);
            Assert.Equal(BindingMode.TwoWay, toggleBinding!.Mode);
            Assert.Equal(nameof(AboutSettingsViewModel.AutoUpdateEnabled), toggleBinding.Path.Path);
        });
    }

    [Fact]
    public void 支持链接面板_默认收起_由语言开关决定显示()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AboutSettingsPage();
            Realize(page);

            // 未进页面（未调 OnPageShown）时收起；显隐由 ShowSupportLinks 触发器决定
            var links = CollectLogical<Hyperlink>(page);
            var panel = AncestorPanelLogical(links[0]);
            var trigger = panel.Style.Triggers.OfType<DataTrigger>().Single();
            Assert.Equal(nameof(AboutSettingsViewModel.ShowSupportLinks), ((Binding)trigger.Binding).Path.Path);
            Assert.Equal(Visibility.Collapsed, panel.Visibility);

            page.ViewModel.OnPageShown();

            // 宿主语言为中文时进页面即显示（英文宿主下保持收起），两种情况都不该抛
            Assert.Equal(
                page.ViewModel.ShowSupportLinks ? Visibility.Visible : Visibility.Collapsed,
                panel.Visibility);
        });
    }
}
