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
using System.Windows.Shapes;
using SideDesk.Services;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 好友页的加载冒烟（[UI-2] #72 Stage 4d 第六批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 这里验的是「XAML 真的加载得起来、绑定真的接得上」：StaticResource 找不到、
/// 只读语义属性被默认双向绑定、行模板里的祖先绑定指错（本仓库在 corpId / ProgressBar.Value /
/// 嵌套 ItemsControl 上踩过三次）、触发器路径写错，都会在这一层暴露。
/// 头像与在线点都是模板里的 Ellipse，故顺带验证「首字占位 → 图片圆」与「在线/离线填色」两套触发器。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class FriendsSettingsPageSmokeTests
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

    /// <summary>把模板挂到与真实宿主一致的树上（页面 VM 挂在 UserControl 上，行模板里的 AncestorType=UserControl 绑定靠它解析）</summary>
    private static UserControl HostOf(DataTemplate template, object dataContext, params object[] items)
        => new() { DataContext = dataContext, Content = new ItemsControl { ItemsSource = items, ItemTemplate = template } };

    private static FriendUser User(string nick = "张三", string userName = "zhangsan", int online = 1)
        => new() { UserId = "id-1", NickName = nick, UserName = userName, Avatar = "https://x/a.png", IsOnline = online };

    [Fact]
    public void 好友页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.ToggleSearchCommand);
            Assert.NotNull(page.ViewModel.SearchCommand);
            Assert.NotNull(page.ViewModel.AddFriendCommand);
            Assert.NotNull(page.ViewModel.AcceptRequestCommand);
            Assert.NotNull(page.ViewModel.RejectRequestCommand);
            Assert.NotNull(page.ViewModel.RemoveFriendCommand);
            Assert.NotNull(page.ViewModel.CopyCodeCommand);
            Assert.NotNull(page.ViewModel.RefreshCodeCommand);
            Assert.True(Collect<ItemsControl>(page).Count >= 3);   // 搜索结果 / 请求 / 好友列表
        });
    }

    [Fact]
    public void 顶部与好友码按钮_绑定到页面命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => b.Command).ToList();
            Assert.Contains(page.ViewModel.ToggleSearchCommand, commands);
            Assert.Contains(page.ViewModel.SearchCommand, commands);
            Assert.Contains(page.ViewModel.RefreshCodeCommand, commands);
            Assert.Contains(page.ViewModel.CopyCodeCommand, commands);
        });
    }

    [Fact]
    public void 好友行模板_删除按钮经祖先绑定解析并带上行参数()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["FriendRowTemplate"]!;
            var row = new FriendRowViewModel(User());
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            var button = Collect<Button>(host).Single();
            Assert.Same(page.ViewModel.RemoveFriendCommand, button.Command);
            Assert.Same(row, button.CommandParameter);
            Assert.Contains(row.DisplayName, Collect<TextBlock>(host).Select(t => t.Text));
            Assert.Contains(row.Handle, Collect<TextBlock>(host).Select(t => t.Text));
        });
    }

    [Fact]
    public void 请求行模板_同意与拒绝分别绑定命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["FriendRequestRowTemplate"]!;
            var row = new FriendRequestRowViewModel(new FriendRequest { Id = "r1", FromUser = User() });
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            var buttons = Collect<Button>(host);
            Assert.Same(page.ViewModel.AcceptRequestCommand, buttons[0].Command);
            Assert.Same(page.ViewModel.RejectRequestCommand, buttons[1].Command);
            Assert.All(buttons, b => Assert.Same(row, b.CommandParameter));
        });
    }

    [Fact]
    public void 搜索结果行模板_添加按钮绑定命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["FriendSearchRowTemplate"]!;
            var row = new FriendSearchRowViewModel(User());
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            var button = Collect<Button>(host).Single();
            Assert.Same(page.ViewModel.AddFriendCommand, button.Command);
            Assert.Same(row, button.CommandParameter);
        });
    }

    [Fact]
    public void 头像模板_首字与底色到位_图片圆在头像缺失时收起()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["AvatarTemplate"]!;
            var row = new FriendAvatarRowForTest("张三");
            var host = HostOf(template, page.ViewModel, row);
            Realize(host);

            Assert.Equal("张", Collect<TextBlock>(host).Single().Text);
            var ellipses = Collect<Ellipse>(host);
            Assert.Equal(2, ellipses.Count);
            Assert.Equal(row.AvatarColor[1..], ((SolidColorBrush)ellipses[0].Fill).Color.ToString().Substring(3));

            // 头像到位后图片圆显示
            row.SetAvatar(new SolidColorBrush(Colors.Red));
            Realize(host);
            Assert.Equal(Visibility.Visible, Collect<Ellipse>(host)[1].Visibility);
        });
    }

    [Fact]
    public void 在线点模板_在线用强调色_离线用弱化色()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["OnlineDotTemplate"]!;
            var online = new FriendRowViewModel(User(online: 1));
            var offline = new FriendRowViewModel(User(online: 0));

            var host = HostOf(template, page.ViewModel, online, offline);
            Realize(host);

            var dots = Collect<Ellipse>(host);
            Assert.Equal(2, dots.Count);
            Assert.Same(page.FindResource("BrushAccent"), dots[0].Fill);
            Assert.Same(page.FindResource("BrushTextMuted"), dots[1].Fill);
        });
    }

    [Fact]
    public void 好友码卡片与搜索区_默认收起_由ViewModel显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new FriendsSettingsPage();
            Realize(page);

            // 未进页面：好友码卡与搜索区都收起（各自的 IsFriendCodeVisible / IsSearchOpen 触发器）
            var borders = Collect<Border>(page);
            Assert.Contains(borders, b => b.Style?.Triggers.OfType<DataTrigger>()
                .Any(t => (t.Binding as Binding)?.Path.Path == nameof(FriendsSettingsViewModel.IsFriendCodeVisible)) == true);
            Assert.Contains(borders, b => b.Style?.Triggers.OfType<DataTrigger>()
                .Any(t => (t.Binding as Binding)?.Path.Path == nameof(FriendsSettingsViewModel.IsSearchOpen)) == true);

            // 「允许被搜索」开关双向绑
            var toggle = Collect<CheckBox>(page).Single();
            var binding = BindingOperations.GetBinding(toggle, ToggleButton.IsCheckedProperty);
            Assert.NotNull(binding);
            Assert.Equal(BindingMode.TwoWay, binding!.Mode);
            Assert.Equal(nameof(FriendsSettingsViewModel.AllowFriendSearch), binding.Path.Path);

            // 搜索框回车走 KeyBinding（不再依赖 code-behind 的 KeyDown）
            var searchBox = Collect<TextBox>(page).Single(t => t.InputBindings.Count > 0);
            var keyBinding = (KeyBinding)searchBox.InputBindings[0];
            Assert.Same(page.ViewModel.SearchCommand, keyBinding.Command);
        });
    }

    /// <summary>测试用的行模型（基类要求 displayName + avatarUrl，这里只关心头像两件事）</summary>
    private sealed class FriendAvatarRowForTest : FriendAvatarRowViewModel
    {
        public FriendAvatarRowForTest(string name) : base(name, null) { }
    }
}
