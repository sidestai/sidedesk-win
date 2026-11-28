using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 大模型页的加载冒烟（[UI-2] #72 Stage 4d 第三批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 这里验的是「XAML 真的加载得起来、绑定真的接得上」——StaticResource 找不到、DataTemplate 里祖先绑定写错、
/// 只读语义属性被默认双向绑定（本项目在 corpId 上踩过一次），都会在这一层暴露。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class LlmKeysSettingsPageSmokeTests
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

    /// <summary>从元素往上找最近的 Border（表单卡片）</summary>
    private static Border AncestorBorder(DependencyObject element)
    {
        DependencyObject? p = VisualTreeHelper.GetParent(element);
        while (p != null && p is not Border) p = VisualTreeHelper.GetParent(p);
        Assert.NotNull(p);
        return (Border)p!;
    }

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    /// <summary>把表单卡片撑成可见的替身 VM：只为让卡片内的控件与模板真正成形并挂上绑定</summary>
    private sealed class FormOnStub
    {
        public bool IsFormVisible { get; set; } = true;

        public bool HasEmptyText { get; set; }

        public bool HasKeyUrl { get; set; } = true;

        public bool IsFormStatusVisible { get; set; } = true;

        public bool IsFormStatusError { get; set; } = true;

        public bool IsBaseUrlReadOnly { get; set; } = true;

        public string SyncHint { get; set; } = "同步说明";

        public string KeyUrlText { get; set; } = "获取地址: https://example.com/key";

        public string FormStatusText { get; set; } = "状态行";

        public string BaseUrlText { get; set; } = "https://api.example.com";

        public string ModelIdText { get; set; } = "m1";

        public string NameText { get; set; } = "";

        public string ApiKeyText { get; set; } = "sk-test";

        public LlmProviderOption? SelectedProvider { get; set; }

        public ObservableCollection<LlmKeyRowViewModel> Keys { get; } = new();

        public List<LlmProviderOption> ProviderOptions { get; } = new()
        {
            LlmProviderOption.Header("中国"),
            LlmProviderOption.Provider(new AIModelInfo { Id = "deepseek", Name = "DeepSeek", Region = "cn" }),
        };
    }

    [Fact]
    public void 大模型页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new LlmKeysSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);                      // XAML 树真的建出来了
            Assert.NotNull(Collect<ItemsControl>(page).FirstOrDefault());   // Key 列表容器在

            var buttons = Collect<Button>(page);
            Assert.Contains(buttons, b => ReferenceEquals(b.Command, page.ViewModel.AddKeyCommand));
        });
    }

    [Fact]
    public void 页面命令_七个都非空且互不相同()
    {
        Sta(() =>
        {
            EnsureThemeResources();
            var vm = new LlmKeysSettingsPage().ViewModel;

            var commands = new object[]
            {
                vm.AddKeyCommand, vm.EditKeyCommand, vm.UseKeyCommand, vm.DeleteKeyCommand,
                vm.SaveFormCommand, vm.CancelFormCommand, vm.OpenKeyUrlCommand,
            };
            Assert.All(commands, c => Assert.NotNull(c));
            Assert.Equal(7, commands.Distinct().Count());
        });
    }

    [Fact]
    public void 表单卡片_默认收起_且接入地址只读绑定为单向()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new LlmKeysSettingsPage();
            Realize(page);

            var baseUrl = Collect<TextBox>(page)
                .FirstOrDefault(t => PathOf(t, TextBox.TextProperty) == nameof(LlmKeysSettingsViewModel.BaseUrlText));
            Assert.NotNull(baseUrl);
            Assert.True(baseUrl!.IsReadOnly);

            // 只读语义属性必须 OneWay：默认双向写回只读属性会在挂绑定时报错
            var readOnlyBinding = BindingOperations.GetBinding(baseUrl, TextBox.IsReadOnlyProperty);
            Assert.NotNull(readOnlyBinding);
            Assert.Equal(BindingMode.OneWay, readOnlyBinding!.Mode);

            // 未进页面时表单收起（卡片自身 Collapsed）
            Assert.Equal(Visibility.Collapsed, AncestorBorder(baseUrl).Visibility);
        });
    }

    [Fact]
    public void Key行模板_三个按钮经祖先绑定解析_使用中隐藏使用按钮()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new LlmKeysSettingsPage();
            var template = (System.Windows.DataTemplate)page.Resources["LlmKeyRowTemplate"]!;
            var inUse = new LlmKeyRowViewModel("deepseek", "DeepSeek", "sk-abcde••••••••", isInUse: true);
            var idle = new LlmKeyRowViewModel("openai", "OpenAI", "sk-open••••••••", isInUse: false);

            // DataContext 与真实宿主一致：页面 VM 挂在整棵树上，行模板内的祖先绑定靠它解析
            var host = new Border
            {
                DataContext = page.ViewModel,
                Child = new ItemsControl { ItemsSource = new[] { inUse, idle }, ItemTemplate = template },
            };
            Realize(host);

            var buttons = Collect<Button>(host);
            var edit = buttons.Single(b => ReferenceEquals(b.Command, page.ViewModel.EditKeyCommand)
                                           && ReferenceEquals(b.CommandParameter, inUse));
            var use = buttons.Single(b => ReferenceEquals(b.Command, page.ViewModel.UseKeyCommand)
                                          && ReferenceEquals(b.CommandParameter, inUse));
            var delete = buttons.Single(b => ReferenceEquals(b.Command, page.ViewModel.DeleteKeyCommand)
                                             && ReferenceEquals(b.CommandParameter, inUse));
            Assert.Same(inUse, edit.CommandParameter);
            Assert.Same(inUse, use.CommandParameter);
            Assert.Same(inUse, delete.CommandParameter);

            // 使用中隐藏「使用」；未使用的一行保留
            Assert.Equal(2, Collect<Button>(host).Count(b => ReferenceEquals(b.Command, page.ViewModel.UseKeyCommand)));
            Assert.Equal(Visibility.Collapsed, Collect<Button>(host)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.UseKeyCommand)
                             && ReferenceEquals(b.CommandParameter, inUse)).Visibility);
            Assert.Equal(Visibility.Visible, Collect<Button>(host)
                .Single(b => ReferenceEquals(b.Command, page.ViewModel.UseKeyCommand)
                             && ReferenceEquals(b.CommandParameter, idle)).Visibility);
        });
    }

    [Fact]
    public void 表单卡片_下拉分组标题置灰_申请地址链接单向绑定()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            // 用替身把卡片撑成可见，卡片内的绑定与模板才会真正挂上
            var page = new LlmKeysSettingsPage { DataContext = new FormOnStub() };
            Realize(page);

            var combo = Collect<ComboBox>(page)
                .FirstOrDefault(c => PathOf(c, ItemsControl.ItemsSourceProperty) == nameof(FormOnStub.ProviderOptions));
            Assert.NotNull(combo);

            // 分组标题行由 ItemContainerStyle 的 IsHeader 触发器置灰禁用
            var trigger = combo!.ItemContainerStyle!.Triggers.OfType<DataTrigger>().Single();
            Assert.Equal(nameof(LlmProviderOption.IsHeader), ((Binding)trigger.Binding).Path.Path);
            var setters = trigger.Setters.OfType<Setter>().ToList();
            Assert.Contains(setters, s => s.Property == UIElement.IsEnabledProperty && Equals(s.Value, false));

            // 申请地址是 Hyperlink（内容元素，走逻辑树），命令绑到页面命令、文案用 Run 单向绑定
            var hyperlink = CollectLogical<Hyperlink>(page).Single();
            Assert.Equal(nameof(LlmKeysSettingsViewModel.OpenKeyUrlCommand),
                BindingOperations.GetBinding(hyperlink, Hyperlink.CommandProperty)?.Path.Path);
            var run = CollectLogical<Run>(hyperlink).Single();
            var runBinding = BindingOperations.GetBinding(run, Run.TextProperty);
            Assert.NotNull(runBinding);
            Assert.Equal(BindingMode.OneWay, runBinding!.Mode);
            Assert.Equal(nameof(FormOnStub.KeyUrlText), runBinding.Path.Path);
        });
    }
}
