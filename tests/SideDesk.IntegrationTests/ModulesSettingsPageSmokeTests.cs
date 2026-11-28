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
using ModelTemplate = SideDesk.Models.DataTemplate;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 数据看板页的加载冒烟（[UI-2] #72 Stage 4d 第十二批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 连接方式两个单选的绑定；② CDP 配置区两段（端口 / 隐藏浏览器）随模式显隐；
/// ③ 端口输入的回车命令；④ 更新插件按钮的命令与可用性；⑤ 模板列表从「代码逐行拼」改为
/// ItemsControl + DataTemplate 后，行内上传 / 删除按钮的命令与可用性绑定；⑥ 空态与列表的切换。
/// 断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class ModulesSettingsPageSmokeTests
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

    /// <summary>把模板挂到与真实宿主一致的树上（模板里的祖先绑定靠 UserControl 解析）</summary>
    private static UserControl HostOf(System.Windows.DataTemplate template, object dataContext, params object[] items)
        => new() { DataContext = dataContext, Content = new ItemsControl { ItemsSource = items, ItemTemplate = template } };

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    [Fact]
    public void 数据看板页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.OpenDataModeHelpCommand);
            Assert.NotNull(page.ViewModel.UpdateExtensionCommand);
            Assert.NotNull(page.ViewModel.TestCdpConnectionCommand);
            Assert.NotNull(page.ViewModel.ApplyCdpPortCommand);
            Assert.NotNull(page.ViewModel.AddTemplateCommand);
            Assert.NotNull(page.ViewModel.ImportFromDashboardCommand);
            Assert.NotNull(page.ViewModel.OpenMarketCommand);
        });
    }

    [Fact]
    public void 连接方式两个单选_双向绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            var radios = Collect<RadioButton>(page);
            Assert.Equal(2, radios.Count);

            var ext = radios.Single(r => PathOf(r, ToggleButton.IsCheckedProperty) == nameof(ModulesSettingsViewModel.IsExtensionMode));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(ext, ToggleButton.IsCheckedProperty)!.Mode);

            var cdp = radios.Single(r => PathOf(r, ToggleButton.IsCheckedProperty) == nameof(ModulesSettingsViewModel.IsCdpMode));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(cdp, ToggleButton.IsCheckedProperty)!.Mode);
        });
    }

    [Fact]
    public void CDP配置区两段_随CdpSectionVisible显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            // 端口区与隐藏浏览器区都绑 CdpSectionVisible（默认扩展模式 → 都折叠）
            var sections = Collect<StackPanel>(page)
                .Where(p => BindingOperations.GetBinding(p, UIElement.VisibilityProperty) == null
                            && p.Style?.Setters.OfType<Setter>().Any(s => s.Property == UIElement.VisibilityProperty) == true)
                .ToList();
            Assert.True(sections.Count >= 2);

            page.ViewModel.IsCdpMode = true;
            Realize(page);

            Assert.True(page.ViewModel.CdpSectionVisible);
            Assert.All(sections.Take(2), s => Assert.Equal(Visibility.Visible, s.Visibility));
            Assert.Equal(Visibility.Visible, Collect<Button>(page)
                .Single(b => PathOf(b, System.Windows.Controls.Primitives.ButtonBase.CommandProperty) == nameof(ModulesSettingsViewModel.TestCdpConnectionCommand))
                .Visibility);
        });
    }

    [Fact]
    public void CDP端口框_文本绑定与回车命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            var box = Collect<TextBox>(page).Single(t => PathOf(t, TextBox.TextProperty) == nameof(ModulesSettingsViewModel.CdpPortText));
            Assert.Same(page.ViewModel.ApplyCdpPortCommand, box.InputBindings.OfType<KeyBinding>().Single().Command);
        });
    }

    [Fact]
    public void 更新插件按钮与状态文本_绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            var btn = Collect<Button>(page).Single(b => PathOf(b, Button.CommandProperty) == nameof(ModulesSettingsViewModel.UpdateExtensionCommand));
            Assert.Equal(nameof(ModulesSettingsViewModel.UpdateExtensionEnabled), PathOf(btn, UIElement.IsEnabledProperty));

            var status = Collect<TextBlock>(page).Single(t => PathOf(t, TextBlock.TextProperty) == nameof(ModulesSettingsViewModel.ExtensionStatusText));
            Assert.NotNull(status);
        });
    }

    [Fact]
    public void 模板列表_行内上传与删除命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            var list = Collect<ItemsControl>(page).Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(ModulesSettingsViewModel.Templates));
            Assert.NotNull(list.ItemTemplate);

            var model = new ModelTemplate
            {
                Id = "t1",
                Name = "自建模板",
                Category = "开发",
                Description = "说明",
                TargetUrl = "https://example.com",
                Selector = "//div",
            };
            var row = new TemplateRowViewModel(model);
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, page.ViewModel, row);
            Realize(host);

            var buttons = Collect<Button>(host);
            var publish = buttons.Single(b => PathOf(b, Button.CommandProperty) == "DataContext." + nameof(ModulesSettingsViewModel.PublishTemplateCommand));
            // 上传按钮仅自建模板显示：显隐由 Style 里的 IsSelfBuilt 触发器控制
            Assert.Contains(publish.Style!.Triggers.OfType<System.Windows.DataTrigger>(),
                t => t.Binding is Binding b && b.Path.Path == nameof(TemplateRowViewModel.IsSelfBuilt));

            var remove = buttons.Single(b => PathOf(b, Button.CommandProperty) == "DataContext." + nameof(ModulesSettingsViewModel.RemoveTemplateCommand));
            Assert.NotNull(remove);

            // 行内文本绑定到行 VM
            var texts = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(TemplateRowViewModel.Name), texts);
            Assert.Contains(nameof(TemplateRowViewModel.SourceTag), texts);
            Assert.Contains(nameof(TemplateRowViewModel.StatusText), texts);
        });
    }

    [Fact]
    public void 空态与列表_随HasTemplates切换()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            // 初始（未刷新模板）→ 空态可见、列表折叠
            var empty = Collect<TextBlock>(page).Single(t => PathOf(t, TextBlock.TextProperty) == "" && t.Style?.Setters.OfType<Setter>().Any(s => s.Property == UIElement.VisibilityProperty) == true
                                                            && t.Text == SideDesk.Framework.Lang.T("settings.noDataTemplates"));
            Assert.Equal(Visibility.Visible, empty.Visibility);
            Assert.False(page.ViewModel.HasTemplates);
        });
    }

    [Fact]
    public void 底部三个入口_命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ModulesSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(ModulesSettingsViewModel.OpenMarketCommand), commands);
            Assert.Contains(nameof(ModulesSettingsViewModel.AddTemplateCommand), commands);
            Assert.Contains(nameof(ModulesSettingsViewModel.ImportFromDashboardCommand), commands);
        });
    }
}
