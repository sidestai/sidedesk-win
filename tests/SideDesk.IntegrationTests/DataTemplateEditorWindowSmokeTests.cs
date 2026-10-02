using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 「新建数据模板」编辑器窗口的加载冒烟（[UI-2] #72 Stage 4d 第十二批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释）。
/// <para>
/// 本批专门验证：① 窗口构造后 VM 挂上 DataContext；② 基础信息三个输入与团队下拉的绑定；
/// ③ 显示格式折叠区的触发器；④ 数据点位列表（ItemsControl + DataPointTemplate）行内的命令与可用性绑定；
/// ⑤ 颜色行模板（ColorFieldTemplate）的色块命令与 hex 绑定；⑥ 底部帮助 / 取消 / 保存命令。
/// 窗口不显示，只对 Content 做 Measure/Arrange；模板用 HostOf 单独渲染检查。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class DataTemplateEditorWindowSmokeTests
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

    [Fact]
    public void 编辑器窗口_能构造并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var win = new DataTemplateEditorWindow();
            Assert.IsType<DataTemplateEditorViewModel>(win.DataContext);
            Assert.NotNull(((FrameworkElement)win.Content));

            Realize((FrameworkElement)win.Content);

            var vm = (DataTemplateEditorViewModel)win.DataContext;
            Assert.NotNull(vm.TitleText);
            Assert.Single(vm.Points);
        });
    }

    [Fact]
    public void 基础信息三个输入与团队下拉_绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var win = new DataTemplateEditorWindow();
            Realize((FrameworkElement)win.Content);
            var vm = (DataTemplateEditorViewModel)win.DataContext;

            var paths = Collect<TextBox>((FrameworkElement)win.Content)
                .Select(t => PathOf(t, TextBox.TextProperty)).ToList();
            Assert.Contains(nameof(DataTemplateEditorViewModel.NameText), paths);
            Assert.Contains(nameof(DataTemplateEditorViewModel.DescriptionText), paths);
            Assert.Contains(nameof(DataTemplateEditorViewModel.CategoryText), paths);

            var teamCombo = Collect<ComboBox>((FrameworkElement)win.Content)
                .Single(c => PathOf(c, ItemsControl.ItemsSourceProperty) == nameof(DataTemplateEditorViewModel.TeamOptions));
            Assert.Equal(vm.TeamOptions, teamCombo.ItemsSource);
        });
    }

    [Fact]
    public void 显示格式折叠区_由触发器控制显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var win = new DataTemplateEditorWindow();
            var content = (FrameworkElement)win.Content;
            Realize(content);
            var vm = (DataTemplateEditorViewModel)win.DataContext;

            Assert.False(vm.StyleExpanded);

            vm.ToggleStyleCommand.Execute(null);
            Realize(content);

            Assert.True(vm.StyleExpanded);
            // 折叠区内出现格式串输入框
            Assert.Contains(Collect<TextBox>(content), t => PathOf(t, TextBox.TextProperty) == nameof(DataTemplateEditorViewModel.ValueFormatText));
        });
    }

    [Fact]
    public void 数据点位列表_行模板命令与可用性绑定()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var win = new DataTemplateEditorWindow();
            Realize((FrameworkElement)win.Content);
            var vm = (DataTemplateEditorViewModel)win.DataContext;

            var list = Collect<ItemsControl>((FrameworkElement)win.Content)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(DataTemplateEditorViewModel.Points));
            Assert.NotNull(list.ItemTemplate);

            vm.AddPointCommand.Execute(null);
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, vm, vm.Points[1]);
            Realize(host);

            var remove = Collect<Button>(host)
                .Single(b => PathOf(b, Button.CommandProperty) == "DataContext." + nameof(DataTemplateEditorViewModel.RemovePointCommand));
            Assert.Equal(nameof(TemplatePointViewModel.CanRemove), PathOf(remove, UIElement.IsEnabledProperty));

            var paths = Collect<TextBox>(host).Select(t => PathOf(t, TextBox.TextProperty)).ToList();
            Assert.Contains(nameof(TemplatePointViewModel.VarKey), paths);
            Assert.Contains(nameof(TemplatePointViewModel.TargetUrl), paths);
            Assert.Contains(nameof(TemplatePointViewModel.SelectorText), paths);
            Assert.Contains(nameof(TemplatePointViewModel.IntervalText), paths);

            var headers = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(TemplatePointViewModel.HeaderText), headers);
        });
    }

    [Fact]
    public void 颜色行模板_色块命令与hex绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var win = new DataTemplateEditorWindow();
            var vm = (DataTemplateEditorViewModel)win.DataContext;
            var template = (System.Windows.DataTemplate)win.Resources["ColorFieldTemplate"]!;
            var host = HostOf(template, vm, vm.LabelField);
            Realize(host);

            var swatch = Collect<Border>(host).Single(b => b.InputBindings.OfType<MouseBinding>().Any());
            Assert.Same(vm.LabelField.ToggleSwatchCommand, swatch.InputBindings.OfType<MouseBinding>().Single().Command);

            var hex = Collect<TextBox>(host).Single(t => PathOf(t, TextBox.TextProperty) == nameof(ColorFieldViewModel.ColorHex));
            Assert.NotNull(hex);
        });
    }

    [Fact]
    public void 底部三个按钮_命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var win = new DataTemplateEditorWindow();
            Realize((FrameworkElement)win.Content);
            var vm = (DataTemplateEditorViewModel)win.DataContext;

            var commands = Collect<Button>((FrameworkElement)win.Content).Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(DataTemplateEditorViewModel.SaveCommand), commands);
            Assert.Contains(nameof(DataTemplateEditorViewModel.CancelCommand), commands);
            Assert.Contains(nameof(DataTemplateEditorViewModel.OpenHelpCommand), commands);
            Assert.Contains(nameof(DataTemplateEditorViewModel.AddPointCommand), commands);
        });
    }
}
