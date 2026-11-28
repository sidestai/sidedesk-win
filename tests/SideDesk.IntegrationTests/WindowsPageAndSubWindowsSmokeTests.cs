using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;
using SideDesk.Services;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 微屏窗口页与其两个子窗口的加载冒烟（[UI-2] #72 Stage 4d 第十五批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 页面两区块（本地 / 团队）列表的 ItemsSource 与行模板绑定（显示开关、⋯ 按钮）；
/// ② 两个入口按钮的命令；③ 结构编辑器窗口的树绑定与节点模板；④ 我的分享窗口的列表与状态文本；
/// ⑤ 空态与状态文本的触发器。断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class WindowsPageAndSubWindowsSmokeTests
{
    /// <summary>子窗口冒烟用的最小宿主桩（不触碰真实配置与磁盘）</summary>
    private sealed class StubSeam : IWindowsSeam
    {
        public List<PanelItem> Panels { get; } = new();
        public List<ShareRowData> Shares { get; } = new();

        public List<WindowRowData> LoadLocalRows() => new();
        public System.Threading.Tasks.Task<List<WindowRowData>> LoadTeamRowsAsync()
            => System.Threading.Tasks.Task.FromResult(new List<WindowRowData>());
        public bool HasAccountToken => false;
        public void SetShowInTabs(string localId, bool show) { }
        public string? DockTeamBar(string serverId, string title, string? corpId) => null;
        public void DeleteWindow(string? localId, string? serverId) { }
        public string? GetWindowName(string localId) => "窗口";
        public bool IsLoggedIn => false;
        public System.Threading.Tasks.Task<ShareImportResult> ImportShareAsync(string input)
            => System.Threading.Tasks.Task.FromResult(new ShareImportResult(false, "", false));
        public void RefreshAllMainWindows() { }
        public System.Threading.Tasks.Task<(List<ShareRowData>? Rows, string? Error)> LoadMySharesAsync()
            => System.Threading.Tasks.Task.FromResult<(List<ShareRowData>?, string?)>((Shares, null));
        public System.Threading.Tasks.Task<(bool Ok, string Msg)> CancelShareAsync(string shareId)
            => System.Threading.Tasks.Task.FromResult((true, ""));
        public List<PanelItem> ClonePanels(string localId) => new(Panels);
        public void SavePanels(string localId, List<PanelItem> panels) { }
        public bool CanShareBar(string localId) => false;
        public string? GetBarServerId(string localId) => null;
        public string PanelTypeName(PanelType type) => "类型";
        public string PanelDisplayName(PanelItem panel) => "面板";
    }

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

    // ==================== 页面 ====================

    [Fact]
    public void 微屏窗口页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new WindowsSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.ImportCommand);
            Assert.NotNull(page.ViewModel.MySharesCommand);
            Assert.NotNull(page.ViewModel.RefreshCommand);
        });
    }

    [Fact]
    public void 本地与团队两区块_列表绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new WindowsSettingsPage();
            Realize(page);

            var lists = Collect<ItemsControl>(page)
                .Select(i => PathOf(i, ItemsControl.ItemsSourceProperty))
                .ToList();
            Assert.Contains(nameof(WindowsSettingsViewModel.LocalRows), lists);
            Assert.Contains(nameof(WindowsSettingsViewModel.TeamRows), lists);

            // 两个区块的显隐由 HasLocalRows / HasTeamRows 触发器控制
            var sections = Collect<StackPanel>(page)
                .Count(p => p.Style?.Triggers.OfType<System.Windows.DataTrigger>().Any(t =>
                    t.Binding is Binding b && b.Path.Path is nameof(WindowsSettingsViewModel.HasLocalRows) or nameof(WindowsSettingsViewModel.HasTeamRows)) == true);
            Assert.Equal(2, sections);
        });
    }

    [Fact]
    public void 窗口行模板_显示开关与更多按钮绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new WindowsSettingsPage();
            Realize(page);

            var list = Collect<ItemsControl>(page)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(WindowsSettingsViewModel.LocalRows));
            Assert.NotNull(list.ItemTemplate);

            var seam = new StubSeam();
            var row = new WindowRowViewModel(
                new WindowRowData("1", "窗口一", "原生", "3", "w1", "bar-1", "personal", false, true), seam);
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, page.ViewModel, row);
            Realize(host);

            var toggle = Collect<CheckBox>(host)
                .Single(c => PathOf(c, ToggleButton.IsCheckedProperty) == nameof(WindowRowViewModel.ShowInTabs));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(toggle, ToggleButton.IsCheckedProperty)!.Mode);
            Assert.Equal(nameof(WindowRowViewModel.ToggleEnabled), PathOf(toggle, UIElement.IsEnabledProperty));

            // ⋯ 按钮（Click 由 code-behind 处理，这里只断言它存在且带路径图标）
            var more = Collect<Button>(host).Single(b => Collect<System.Windows.Shapes.Path>(b).Any());
            Assert.NotNull(more);

            var texts = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(WindowRowViewModel.Index), texts);
            Assert.Contains(nameof(WindowRowViewModel.TypeText), texts);
            Assert.Contains(nameof(WindowRowViewModel.ModuleText), texts);
        });
    }

    [Fact]
    public void 两个入口按钮_命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new WindowsSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(WindowsSettingsViewModel.ImportCommand), commands);
            Assert.Contains(nameof(WindowsSettingsViewModel.MySharesCommand), commands);
        });
    }

    [Fact]
    public void 空态_由触发器控制显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new WindowsSettingsPage();
            Realize(page);

            var empty = Collect<TextBlock>(page)
                .Single(t => t.Style?.Triggers.OfType<System.Windows.DataTrigger>().Any(tr =>
                    tr.Binding is Binding b && b.Path.Path == nameof(WindowsSettingsViewModel.NoRowsVisible)) == true);
            Assert.NotNull(empty);
        });
    }

    // ==================== 结构编辑器窗口 ====================

    [Fact]
    public void 结构编辑器窗口_树与命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var seam = new StubSeam();
            seam.Panels.Add(new PanelItem { Id = "p1", Type = PanelType.StickyNotes, Title = "便签一" });
            seam.Panels.Add(new PanelItem
            {
                Id = "g1",
                Type = PanelType.Group,
                Title = "分组甲",
                ChildPanels = new List<PanelItem> { new() { Id = "p2", Type = PanelType.StickyNotes, Title = "子卡" } },
            });
            var vm = new WindowStructureEditorViewModel(seam, "w1", "窗口一");

            var win = new WindowStructureEditorWindow(vm);
            Assert.Same(vm, win.DataContext);
            Realize((FrameworkElement)win.Content);

            var tree = Collect<TreeView>((FrameworkElement)win.Content).Single();
            Assert.Equal(nameof(WindowStructureEditorViewModel.Nodes), PathOf(tree, ItemsControl.ItemsSourceProperty));

            var commands = Collect<Button>((FrameworkElement)win.Content)
                .Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(WindowStructureEditorViewModel.SaveCommand), commands);
            Assert.Contains(nameof(WindowStructureEditorViewModel.CancelCommand), commands);
        });
    }

    [Fact]
    public void 结构编辑器节点模板_标题与附加信息绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var seam = new StubSeam();
            var vm = new WindowStructureEditorViewModel(seam, "w1", "窗口一");
            var win = new WindowStructureEditorWindow(vm);

            var tree = Collect<TreeView>((FrameworkElement)win.Content).Single();
            var template = tree.ItemTemplate!;
            var node = new WindowTreeNodeViewModel(
                new PanelItem { Id = "g1", Type = PanelType.Group, Title = "分组甲" }, "分组甲", "(2 项)");
            var host = HostOf(template, vm, node);
            Realize(host);

            var texts = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(WindowTreeNodeViewModel.HeaderText), texts);
            Assert.Contains(nameof(WindowTreeNodeViewModel.ExtraText), texts);
        });
    }

    // ==================== 我的分享窗口 ====================

    [Fact]
    public void 我的分享窗口_列表与状态文本绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var seam = new StubSeam();
            seam.Shares.Add(new ShareRowData("s1", "窗口A", "窗", "引用", "CODE1", "∞", "1", "7", "2", "2026-10-03 10:00", false));
            var vm = new MySharesViewModel(seam);
            // 构造里的加载是 fire-and-forget，这里同步等一次
            vm.LoadAsync().GetAwaiter().GetResult();

            var win = new MySharesWindow(vm);
            Assert.Same(vm, win.DataContext);
            Realize((FrameworkElement)win.Content);

            var list = Collect<ItemsControl>((FrameworkElement)win.Content)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(MySharesViewModel.Rows));
            Assert.NotNull(list.ItemTemplate);

            var status = Collect<TextBlock>((FrameworkElement)win.Content)
                .Single(t => PathOf(t, TextBlock.TextProperty) == nameof(MySharesViewModel.StatusText));
            Assert.NotNull(status);

            var row = vm.Rows[0];
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, vm, row);
            Realize(host);

            var cancelBtn = Collect<Button>(host).Single(b => PathOf(b, UIElement.IsEnabledProperty) == nameof(ShareRowViewModel.CancelEnabled));
            Assert.NotNull(cancelBtn);

            var rowTexts = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(ShareRowViewModel.TitleText), rowTexts);
            Assert.Contains(nameof(ShareRowViewModel.DetailText), rowTexts);
        });
    }
}
