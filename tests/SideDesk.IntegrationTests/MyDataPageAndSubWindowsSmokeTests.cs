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
using SideDesk.Models;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;
using SideDesk.Services;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 我的数据页与其四个子窗口的加载冒烟（[UI-2] #72 Stage 4d 第十六批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 概述页七张卡片的模板绑定与点击命令；② 详情窗口的行模板（标题 / 次级说明 /
/// 行内动作 / 待办勾选图标）与状态文本；③ 看板窗口的状态点与行内刷新 / 断开按钮；
/// ④ 添加后台数据项窗口的四个下拉与自定义区显隐触发器；⑤ 变量集窗口的候选勾选列表与确定 / 取消。
/// 断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class MyDataPageAndSubWindowsSmokeTests
{
    /// <summary>子窗口冒烟用的最小宿主桩（不触碰真实配置与磁盘）</summary>
    private sealed class StubSeam : IMyDataSeam
    {
        public MyDataSummary Summary { get; set; } = new(
            1, new DateTime(2026, 10, 3, 9, 0, 0), 2, new DateTime(2026, 10, 3, 8, 0, 0),
            LoggedIn: true, PomodoroToday: 3, LocalVarCount: 1, VariableSetCount: 0, BackgroundVarCount: 0,
            TodoPending: 1, TodoDone: 0, ScreenTimeText: "今日 1 小时", NotesCount: 0, NotesLatest: null);

        public List<StickyRowData> Stickies { get; } = new();
        public List<string> Candidates { get; } = new();

        public MyDataSummary CollectSummary() => Summary;

        public System.Threading.Tasks.Task<OwnershipContext> LoadOwnershipAsync(IEnumerable<string?> serverIds)
            => System.Threading.Tasks.Task.FromResult(new OwnershipContext());

        public string OwnershipText(PanelItem panel, OwnershipContext ctx) => "个人";
        public string ShareCreatorText(PanelItem panel, OwnershipContext ctx) => "";
        public string PanelLocation(WindowConfig window, PanelItem panel) => "窗口A";
        public string FormatDuration(TimeSpan ts) => ts.TotalMinutes.ToString("0") + " 分钟";
        public string FormatNum(double v) => v.ToString("0");

        public List<StickyRowData> LoadStickyRows() => Stickies.ToList();
        public void DeleteSticky(StickyRowData row) { }
        public void TouchSticky(StickyNote note) { }
        public bool StickyMatches(StickyNote note, string? keyword) => true;
        public string StickyPreview(StickyNote note) => "便签预览";

        public List<NoteRowData> LoadNoteRows() => new();
        public void DeleteNote(NoteRowData row) { }
        public void TouchNote(DeskNote note) { }
        public string NotePreview(DeskNote note) => "笔记预览";

        public List<ClipboardRowData> LoadClipboardRows() => new();
        public System.Threading.Tasks.Task<List<(string Scope, string Type, double Today, double Week, double Month)>?> LoadDailyActivityRowsAsync()
            => System.Threading.Tasks.Task.FromResult<List<(string, string, double, double, double)>?>(new());
        public List<TodoRowData> LoadTodoRows() => new();
        public List<VariableRowData> LoadVariableRows() => new();
        public List<VariableSet> LoadVariableSets() => new();
        public string? VariableSetValue(VariableSet set) => null;
        public string VariableSetOpName(string op) => "求和";
        public List<(VariableSet Set, string? Value)> RemoteVariableSets() => new();
        public System.Threading.Tasks.Task PullRemoteVariableSetsAsync() => System.Threading.Tasks.Task.CompletedTask;
        public System.Threading.Tasks.Task<bool> DeleteRemoteVariableSetAsync(VariableSet set) => System.Threading.Tasks.Task.FromResult(true);
        public void DeleteLocalVariableSet(VariableSet set) { }
        public void AddLocalVariableSet(VariableSet set) { }
        public bool IsVarKeyDuplicateLocally(string varKey, string? teamId, string? excludeItemId) => false;
        public System.Threading.Tasks.Task<bool> CheckVarKeyAsync(string varKey, string? teamId) => System.Threading.Tasks.Task.FromResult(true);
        public List<string> VariableCandidates() => Candidates.ToList();
        public Dictionary<string, List<string>> RunningVariableValues() => new();
        public List<string> ResolveSourceKeys(VariableSet set, List<string> candidates) => new();
        public string ComputeValue(VariableSet set, Dictionary<string, List<string>> running) => "0";
        public List<string> SplitPatterns(string text) => new();

        public System.Threading.Tasks.Task<List<ScreenTimeRowData>> LoadScreenTimeAsync(string granularity, DateTime? from, DateTime? to)
            => System.Threading.Tasks.Task.FromResult(new List<ScreenTimeRowData>());

        public List<DashboardItemRowData> DashboardRows { get; } = new();
        public List<DashboardItemRowData> LoadDashboardItems() => DashboardRows.ToList();
        public string DashboardItemState(DataDashboardItem item) => "Connected";
        public bool HasDashboardConnection(DataDashboardItem item) => true;
        public void DisconnectDashboardItem(DataDashboardItem item) { }
        public System.Threading.Tasks.Task RefreshDashboardItemAsync(DataDashboardItem item) => System.Threading.Tasks.Task.CompletedTask;
        public void AddBackgroundDashboardItem(DataDashboardItem item) { }
        public bool IsDuplicateDashboardSource(DataDashboardItem item) => false;
        public List<Models.DataTemplate> LoadTemplates() => new();
        public List<BrowserOption> LoadBrowsers() => new();
        public System.Threading.Tasks.Task<List<Services.Team>?> LoadTeamsAsync()
            => System.Threading.Tasks.Task.FromResult<List<Services.Team>?>(new List<Services.Team>());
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

    [Fact]
    public void 我的数据页_能加载并挂上ViewModel与七张卡片()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new MyDataSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.Equal(7, page.ViewModel.Cards.Count);
            Assert.NotNull(page.ViewModel.OpenDashboardCommand);
        });
    }

    [Fact]
    public void 卡片模板_图标与文案与点击命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new MyDataSettingsPage();
            Realize(page);

            var list = Collect<ItemsControl>(page)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(MyDataSettingsViewModel.Cards));
            Assert.NotNull(list.ItemTemplate);

            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, page.ViewModel, page.ViewModel.Cards[0]);
            Realize(host);

            var path = Collect<System.Windows.Shapes.Path>(host)
                .Single(p => PathOf(p, System.Windows.Shapes.Path.DataProperty) == nameof(MyDataCardViewModel.IconData));
            Assert.NotNull(path);

            var texts = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(MyDataCardViewModel.Title), texts);
            Assert.Contains(nameof(MyDataCardViewModel.Summary), texts);

            var border = Collect<Border>(host).Single(b => b.InputBindings.OfType<MouseBinding>().Any());
            Assert.Same(page.ViewModel.Cards[0].OpenCommand, border.InputBindings.OfType<MouseBinding>().Single().Command);
        });
    }

    [Fact]
    public void 详情窗口_行模板与状态文本绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var vm = new StickyDetailViewModel(new StubSeam(), (row, saved) => { });
            var win = new MyDataDetailWindow(vm);
            Assert.Same(vm, win.DataContext);
            Realize((FrameworkElement)win.Content);

            var list = Collect<ItemsControl>((FrameworkElement)win.Content)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(MyDataDetailViewModelBase.Rows));
            Assert.NotNull(list.ItemTemplate);

            var row = new MyDataRowViewModel("标题", "说明", "提示",
                new List<MyDataRowAction> { new("删除", new RelayCommand(() => { })) },
                new RelayCommand(() => { }), isDone: true, showCheckIcon: true);
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate, vm, row);
            Realize(host);

            // 标题用 Emoji.Wpf.TextBlock（便签预览可含 emoji；它遮蔽了 Text 依赖属性，故断言运行文本）
            Assert.Contains("标题", Collect<Emoji.Wpf.TextBlock>(host).Select(t => t.Text));
            var texts = Collect<TextBlock>(host).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(MyDataRowViewModel.Sub), texts);

            // 行内动作按钮（删除）
            var actionBtn = Collect<Button>(host).Single(b => (b.DataContext as MyDataRowAction) != null);
            Assert.Equal("删除", actionBtn.Content);

            // 待办勾选图标：外框 + 勾两个 Path 所在的那个「最内层」Grid（外层布局 Grid 也会包含这两个 Path）
            var grid = Collect<Grid>(host)
                .Where(g => Collect<System.Windows.Shapes.Path>(g).Count() == 2)
                .OrderBy(g => Collect<DependencyObject>(g).Count)
                .First();
            Assert.Contains(grid.Style!.Triggers.OfType<System.Windows.DataTrigger>(),
                t => t.Binding is Binding b && b.Path.Path == nameof(MyDataRowViewModel.ShowCheckIcon));
        });
    }

    [Fact]
    public void 详情窗口_状态文本绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var vm = new ClipboardDetailViewModel(new StubSeam());
            var win = new MyDataDetailWindow(vm);
            Realize((FrameworkElement)win.Content);

            var status = Collect<TextBlock>((FrameworkElement)win.Content)
                .Single(t => PathOf(t, TextBlock.TextProperty) == nameof(MyDataDetailViewModelBase.StatusText));
            Assert.NotNull(status);
        });
    }

    [Fact]
    public void 看板窗口_状态点与行内按钮绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var stub = new StubSeam();
            stub.DashboardRows.Add(new DashboardItemRowData(
                new DataDashboardItem { Label = "计数", Value = "7", VarKey = "q.cnt", TargetUrl = "https://a", RefreshIntervalSeconds = 60 },
                "窗口A"));
            var vm = new MyDataDashboardViewModel(stub);
            var win = new DashboardListWindow(vm);
            Realize((FrameworkElement)win.Content);

            var list = Collect<ItemsControl>((FrameworkElement)win.Content)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(MyDataDashboardViewModel.Rows));
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate!, vm, vm.Rows[0]);
            Realize(host);

            var dot = Collect<System.Windows.Shapes.Ellipse>(host)
                .Single(e => PathOf(e, System.Windows.Shapes.Shape.FillProperty) == nameof(DashboardItemRowViewModel.StateColor));
            Assert.NotNull(dot);

            var commands = Collect<Button>(host).Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(DashboardItemRowViewModel.RefreshCommand), commands);
            Assert.Contains(nameof(DashboardItemRowViewModel.DisconnectCommand), commands);
        });
    }

    [Fact]
    public void 添加后台数据项窗口_下拉与显隐触发器绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var vm = new AddBackgroundDashItemViewModel(new StubSeam());
            var win = new AddBackgroundDashItemWindow(vm);
            Realize((FrameworkElement)win.Content);

            var combos = Collect<ComboBox>((FrameworkElement)win.Content)
                .Select(c => PathOf(c, ItemsControl.ItemsSourceProperty)).ToList();
            Assert.Contains(nameof(AddBackgroundDashItemViewModel.TemplateOptions), combos);
            Assert.Contains(nameof(AddBackgroundDashItemViewModel.BrowserOptions), combos);
            Assert.Contains(nameof(AddBackgroundDashItemViewModel.TeamOptions), combos);

            var commands = Collect<Button>((FrameworkElement)win.Content)
                .Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(AddBackgroundDashItemViewModel.OkCommand), commands);
            Assert.Contains(nameof(AddBackgroundDashItemViewModel.CancelCommand), commands);

            // 自定义区显隐由 DataTrigger 控制
            var custom = Collect<StackPanel>((FrameworkElement)win.Content)
                .Single(p => p.Style?.Triggers.OfType<System.Windows.DataTrigger>()
                    .Any(t => t.Binding is Binding b && b.Path.Path == nameof(AddBackgroundDashItemViewModel.CustomPanelVisible)) == true);
            Assert.Equal(Visibility.Visible, custom.Visibility);   // 默认「无模板」→ 可见
        });
    }

    [Fact]
    public void 变量集窗口_候选勾选与命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var stub = new StubSeam();
            stub.Candidates.AddRange(new[] { "q.a", "q.b" });
            var vm = new VariableSetEditViewModel(stub);
            var win = new VariableSetEditWindow(vm);
            Realize((FrameworkElement)win.Content);

            var list = Collect<ItemsControl>((FrameworkElement)win.Content)
                .Single(i => PathOf(i, ItemsControl.ItemsSourceProperty) == nameof(VariableSetEditViewModel.Candidates));
            var host = HostOf((System.Windows.DataTemplate)list.ItemTemplate!, vm, vm.Candidates.ToArray());
            Realize(host);

            var checks = Collect<CheckBox>(host);
            Assert.Equal(2, checks.Count);
            Assert.All(checks, c => Assert.Equal(BindingMode.TwoWay,
                BindingOperations.GetBinding(c, ToggleButton.IsCheckedProperty)!.Mode));

            var commands = Collect<Button>((FrameworkElement)win.Content)
                .Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(VariableSetEditViewModel.OkCommand), commands);
            Assert.Contains(nameof(VariableSetEditViewModel.CancelCommand), commands);
            Assert.Contains(nameof(VariableSetEditViewModel.SelectAllCommand), commands);
        });
    }
}
