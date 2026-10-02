using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 程序管理页的加载冒烟（[UI-2] #72 Stage 4d 第五批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 这里验的是「XAML 真的加载得起来、绑定真的接得上」：StaticResource 找不到、
/// 只读语义属性被默认双向绑定（本项目在 corpId / ProgressBar.Value 上踩过两次）、
/// 行模板里的祖先绑定写错、触发器路径写错，都会在这一层暴露。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class ProgramManagerSettingsPageSmokeTests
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

    /// <summary>深度优先收集逻辑树元素（Popup 关闭时不在视觉树上）</summary>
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

    /// <summary>卡片里的 UserData 标题（边距签名 0,8,0,4；找不到时把实际边距抛出来便于定位）</summary>
    private static TextBlock FindProfileTitle(DependencyObject host) { var texts = Collect<TextBlock>(host); return texts.FirstOrDefault(t => t.Margin == new Thickness(0, 8, 0, 4)) ?? throw new InvalidOperationException("未找到 UserData 标题；收集到 " + texts.Count + " 个 TextBlock，边距依次: " + string.Join(" | ", texts.Select(t => t.Margin.ToString()))); }
    /// <summary>把模板挂到与真实宿主一致的树上（页面 VM 挂在 UserControl 上，行模板里的 AncestorType=UserControl 绑定靠它解析）</summary>
    private static UserControl HostOf(DataTemplate template, object dataContext, params object[] items)
        => new()
        {
            DataContext = dataContext,
            Content = new ItemsControl { ItemsSource = items, ItemTemplate = template },
        };

    [Fact]
    public void 程序管理页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ProgramManagerSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.AddProgramCommand);
            Assert.NotNull(page.ViewModel.RemoveProgramCommand);
            Assert.NotNull(page.ViewModel.AddBrowserCommand);
            Assert.NotNull(page.ViewModel.RemoveBrowserCommand);
            Assert.NotNull(page.ViewModel.AddProfileCommand);
            Assert.NotNull(page.ViewModel.RemoveProfileCommand);
            Assert.NotNull(page.ViewModel.SelectProfileBaseDirCommand);
            Assert.NotNull(page.ViewModel.ShowAllAppsCommand);
            Assert.True(Collect<ItemsControl>(page).Count >= 3);   // 图标墙 / 程序列表 / 浏览器列表
        });
    }

    [Fact]
    public void 三段工具栏按钮_全部绑定到页面命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ProgramManagerSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => b.Command).ToList();
            Assert.Contains(page.ViewModel.AddProgramCommand, commands);
            Assert.Contains(page.ViewModel.AddBrowserCommand, commands);
            Assert.Contains(page.ViewModel.SelectProfileBaseDirCommand, commands);
            Assert.Contains(page.ViewModel.ShowAllAppsCommand, commands);   // 「更多」瓦片也是按钮
        });
    }

    [Fact]
    public void 程序行模板_删除按钮经祖先绑定解析并带上行参数()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ProgramManagerSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["ProgramRowTemplate"]!;
            var row = new ProgramRowViewModel("p1", "记事本", @"C:\w\note.exe");
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            var button = Collect<Button>(host).Single();
            Assert.Same(page.ViewModel.RemoveProgramCommand, button.Command);
            Assert.Same(row, button.CommandParameter);
        });
    }

    [Fact]
    /// <summary>卡片里的 UserData 标题（边距签名 0,8,0,4；找不到时把实际边距抛出来便于定位）</summary>
    public void 浏览器卡片模板_三个按钮与UserData标题随条数显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ProgramManagerSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["BrowserCardTemplate"]!;
            var browser = new BrowserRowViewModel("b1", "Chrome", @"C:\c\chrome.exe");
            var host = HostOf(template, page.ViewModel, browser);
            Realize(host);

            var buttons = Collect<Button>(host);
            Assert.Same(page.ViewModel.RemoveBrowserCommand, buttons[0].Command);
            Assert.Same(browser, buttons[0].CommandParameter);
            Assert.Same(page.ViewModel.AddProfileCommand, buttons[1].Command);

            // 没有 UserData 时标题收起（按触发器定位，与语言无关）
            var title = FindProfileTitle(host);
            Assert.Equal(Visibility.Collapsed, title.Visibility);

            // 加一条 UserData 后：标题出现，删除按钮绑到 RemoveProfileCommand 且参数带浏览器 id
            var profile = new ProfileRowViewModel(browser.Id, "u1", "工作", @"D:\ud\work");
            browser.Profiles.Add(profile);
            var host2 = HostOf(template, page.ViewModel, browser);
            Realize(host2);

            var title2 = FindProfileTitle(host2);
            Assert.Equal(Visibility.Visible, title2.Visibility);

            var profileButton = Collect<Button>(host2)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.RemoveProfileCommand));
            Assert.Same(profile, profileButton.CommandParameter);
            Assert.Equal(browser.Id, profile.BrowserId);
        });
    }

    [Fact]
    public void 图标瓦片模板_图标未到达时显示占位矢量()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ProgramManagerSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["InstalledAppTileTemplate"]!;
            var tile = new InstalledAppTileViewModel("记事本", @"C:\icons\note.png");
            var host = HostOf(template, page.ViewModel, tile);
            Realize(host);

            var image = Collect<Image>(host).Single();
            var placeholder = Collect<System.Windows.Shapes.Path>(host).Single();
            Assert.Equal(Visibility.Collapsed, image.Visibility);   // 还没图标
            Assert.Equal(Visibility.Visible, placeholder.Visibility);

            // 图标到位后互换（验证 DataTrigger 绑的是 Icon）
            tile.SetIcon(new object());
            Realize(host);

            Assert.Equal(Visibility.Visible, Collect<Image>(host).Single().Visibility);
            Assert.Equal(Visibility.Collapsed, Collect<System.Windows.Shapes.Path>(host).Single().Visibility);
        });
    }

    [Fact]
    public void 全部应用浮层_开合绑到ViewModel且行模板可解析()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ProgramManagerSettingsPage();
            Realize(page);

            var popup = CollectLogical<Popup>(page).SingleOrDefault();
            Assert.NotNull(popup);
            var binding = BindingOperations.GetBinding(popup!, Popup.IsOpenProperty);
            Assert.NotNull(binding);
            Assert.Equal(nameof(ProgramManagerSettingsViewModel.IsAllAppsOpen), binding!.Path.Path);
            Assert.Equal(BindingMode.TwoWay, binding.Mode);
            Assert.False(popup.IsOpen);

            // 浮层行模板：名称与副标题绑定到位
            var rowTemplate = (System.Windows.DataTemplate)page.Resources["AllAppRowTemplate"]!;
            var row = new InstalledAppRowViewModel("记事本", "1.2.3  Acme", @"C:\icons\note.png");
            var host = HostOf(rowTemplate, page.ViewModel, row);
            Realize(host);

            var texts = Collect<TextBlock>(host).Select(t => t.Text).ToList();
            Assert.Contains("记事本", texts);
            Assert.Contains("1.2.3  Acme", texts);
            Assert.Equal("Icon", PathOf(Collect<Image>(host).Single(), Image.SourceProperty));
        });
    }
}
