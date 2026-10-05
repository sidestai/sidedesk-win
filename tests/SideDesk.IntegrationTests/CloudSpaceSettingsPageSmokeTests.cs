using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 云空间页与两个编辑器窗口的加载冒烟（[UI-2] #72 Stage 4d 第七批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 除常规的「XAML 能加载、绑定接得上、行模板祖先绑定解析」外，本批专门验两件事：
/// ① 「添加云空间」按钮的 ContextMenu 靠 <c>PlacementTarget.Tag</c> 拿到页面 VM（不然菜单项命令为空）；
/// ② 两个编辑器窗口里的 <c>PasswordBox</c>（Password 不是依赖属性、无法绑定）在构造时是否已与 VM 同步。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class CloudSpaceSettingsPageSmokeTests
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
    private static UserControl HostOf(System.Windows.DataTemplate template, object dataContext, params object[] items)
        => new() { DataContext = dataContext, Content = new ItemsControl { ItemsSource = items, ItemTemplate = template } };

    /// <summary>编辑器用的最小域替身（只满足构造所需的接口）</summary>
    private sealed class StubStore : ICloudSpaceStore
    {
        public IReadOnlyList<CloudSpace> Spaces { get; } = Array.Empty<CloudSpace>();

        public string DisplayName(CloudSpace space) => space.Name;

        public string DisplayUrl(CloudSpace space) => space.Url;

        public void AddSpace(CloudSpace space) { }

        public void UpdateSpace(CloudSpace space) { }

        public void DeleteSpace(string id) { }

        public WebDavSource? FindWebDav(string id) => null;

        public void AddWebDav(WebDavSource source) { }

        public void UpdateWebDav(WebDavSource source) { }

        public void DeleteWebDav(string id) { }

        public string EncryptWebDavPassword(string plain) => "enc:" + plain;

        public S3Source? FindS3(string id) => null;

        public void AddS3(S3Source source) { }

        public void UpdateS3(S3Source source) { }

        public void DeleteS3(string id) { }

        public string EncryptS3Secret(string plain) => "enc:" + plain;
    }

    [Fact]
    public void 云空间页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new CloudSpaceSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.AddWebDavSpaceCommand);
            Assert.NotNull(page.ViewModel.AddS3SpaceCommand);
            Assert.NotNull(page.ViewModel.OpenSpaceCommand);
            Assert.NotNull(page.ViewModel.EditSpaceCommand);
            Assert.NotNull(page.ViewModel.DeleteSpaceCommand);
            Assert.NotNull(Collect<ItemsControl>(page).FirstOrDefault());
        });
    }

    [Fact]
    public void 行模板_三个按钮经祖先绑定解析_内置行只留打开()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new CloudSpaceSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["CloudSpaceRowTemplate"]!;
            var custom = new CloudSpaceRowViewModel("p1", "☁️", "我的网盘", "https://x", false, "我的网盘", null, null, "https://x", null);
            var builtin = new CloudSpaceRowViewModel("b1", "☁️", "百度网盘", "https://pan.baidu.com", true, "百度网盘", null, null, "", null);

            var host = HostOf(template, page.ViewModel, custom, builtin);
            Realize(host);

            var openButtons = Collect<Button>(host)
                .Where(b => ReferenceEquals(b.Command, page.ViewModel.OpenSpaceCommand)).ToList();
            Assert.Equal(2, openButtons.Count);
            Assert.All(openButtons, b => Assert.NotNull(b.CommandParameter));

            var editButtons = Collect<Button>(host)
                .Where(b => ReferenceEquals(b.Command, page.ViewModel.EditSpaceCommand)).ToList();
            var deleteButtons = Collect<Button>(host)
                .Where(b => ReferenceEquals(b.Command, page.ViewModel.DeleteSpaceCommand)).ToList();
            Assert.Equal(2, editButtons.Count);
            Assert.Equal(2, deleteButtons.Count);

            // 内置行：编辑/删除按钮收起，打开保留
            var builtinEdit = editButtons.Single(b => ReferenceEquals(b.CommandParameter, builtin));
            Assert.Equal(Visibility.Collapsed, builtinEdit.Visibility);
            var customEdit = editButtons.Single(b => ReferenceEquals(b.CommandParameter, custom));
            Assert.Equal(Visibility.Visible, customEdit.Visibility);
        });
    }

    [Fact]
    public void 添加菜单_两项命令绑定路径正确且靠Tag取到页面VM()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new CloudSpaceSettingsPage();
            Realize(page);

            var button = Collect<Button>(page).Single(b => b.ContextMenu != null);
            Assert.NotNull(button.Tag);                       // Tag 绑定页面 VM（ContextMenu 靠 PlacementTarget.Tag 解析）

            var menu = button.ContextMenu!;
            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(2, items.Count);
            var paths = items
                .Select(i => BindingOperations.GetBinding(i, MenuItem.CommandProperty)?.Path.Path)
                .ToList();
            Assert.Contains(nameof(CloudSpaceSettingsViewModel.AddS3SpaceCommand), paths);
            Assert.Contains(nameof(CloudSpaceSettingsViewModel.AddWebDavSpaceCommand), paths);

            // 菜单的 DataContext 绑定到 PlacementTarget.Tag
            var menuBinding = BindingOperations.GetBinding(menu, FrameworkElement.DataContextProperty);
            Assert.NotNull(menuBinding);
            Assert.Equal("PlacementTarget.Tag", menuBinding!.Path.Path);
        });
    }

    [Fact]
    public void WebDAV编辑器窗口_能加载_密码框与VM同步()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var store = new StubStore();
            var vm = new CloudSpaceEditViewModel(store, null, () => ("c1", "团队A"))
            {
                ShowMessage = (_, _) => { },
            };
            vm.Name = "自建盘";
            vm.Password = "secret-pw";

            var window = new CloudSpaceEditWindow(vm);
            var root = (FrameworkElement)window.Content;
            Realize(root);

            Assert.Equal(nameof(CloudSpaceEditViewModel.Title), BindingOperations.GetBinding(window, Window.TitleProperty)?.Path.Path);

            var passwordBox = Collect<PasswordBox>(root).Single();
            Assert.Equal("secret-pw", passwordBox.Password);   // 构造时已同步

            passwordBox.Password = "changed";                   // 反向同步
            Assert.Equal("changed", vm.Password);
        });
    }

    [Fact]
    public void S3编辑器窗口_能加载_两个密码框与VM同步()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var source = new S3Source { SecretKeyEncrypted = "" };
            var vm = new S3SourceEditViewModel(new StubStore(), source, () => ("c1", "团队A"))
            {
                ShowMessage = (_, _) => { },
                OpenExternalUrl = _ => { },
            };
            vm.SecretKey = "sk-value";
            vm.SessionToken = "token-value";

            var window = new S3SourceEditWindow(vm);
            var root = (FrameworkElement)window.Content;
            Realize(root);

            var boxes = Collect<PasswordBox>(root);
            Assert.Equal(2, boxes.Count);
            Assert.Contains(boxes, b => b.Password == "sk-value");
            Assert.Contains(boxes, b => b.Password == "token-value");
            Assert.NotNull(Collect<CheckBox>(root).FirstOrDefault());   // 路径风格开关
        });
    }
}
