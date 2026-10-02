using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Controls;
using SideDesk.Services;
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 开发者页与通知测试面板的加载冒烟（[UI-2] #72 Stage 4d；集成工程，见下）。
/// <para>
/// ADR-0011 写明 UI 无自动化回归、**外观必须人工核对**；这里能机器验的是另一件：
/// <b>XAML 真的加载得起来、绑定真的接得上</b>——同一属性写两遍（属性 + Style 元素）、
/// StaticResource 找不到、DataTemplate 里祖先绑定写错，都会在构造或套用时抛出来。
/// 外观对不对，这里验不了，不要误读。
/// </para>
/// <para>
/// 【为何住在集成工程】单元工程有硬前提「测试进程无 WPF Application」：<c>DataLayerTests</c> 的
/// CurrentScope、<c>ThemeV2Tests</c> 的字面量回落分支都依赖它；而 <c>LocalDbService.CurrentScope()</c>
/// 里 <c>(App)Application.Current</c> 是硬转换，进程里只要出现一个裸 Application，就会抛
/// InvalidCastException 污染整个单元测试进程（2026-10-02 实证：DataLayerTests 五例连带红）。
/// 本工程禁并行（IntegrationAssemblyInfo 的 DisableTestParallelization），故在此合并主题词典：
/// StaticResource 查找会走到 Application 资源，不合并则页面加载即抛；且建的是真实 <c>SideDesk.App</c>，
/// 同进程后续用例的 (App)Application.Current 转换仍然成立。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性，见 <c>Ui/UiRendererTests</c> 同款说明），
/// 断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class DeveloperSettingsPageSmokeTests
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

    /// <summary>深度优先找第一个指定类型的元素（视觉树；已 Realize）</summary>
    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T hit) return hit;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindFirst<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    [Fact]
    public void 开发者页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new DeveloperSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.ViewModel.NotificationTest);
            Assert.NotNull(page.ViewModel.CreateCommand);
            Assert.NotNull(page.ViewModel.DeleteCommand);
            Assert.NotNull(page.ViewModel.OpenEnvScanCommand);
            Assert.NotNull(page.Content);                   // XAML 树真的建出来了
            Assert.NotNull(FindFirst<ItemsControl>(page));  // 密钥列表容器在
        });
    }

    [Fact]
    public void 密钥行模板_套用后命令经祖先绑定解析()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new DeveloperSettingsPage();
            var template = (DataTemplate)page.Resources["ApiKeyRowTemplate"]!;
            var row = new ApiKeyRowViewModel(new ApiKeyInfo
            {
                Id = 9,
                Name = "备注",
                Prefix = "sk-abcd",
                CorpId = 5,
                CorpCode = "ENC-123",
                CorpName = "测试团队",
            });

            // DataContext 与真实宿主一致：页面 VM 挂在整棵树上，行模板内的祖先绑定靠它解析
            var host = new Border
            {
                DataContext = page.ViewModel,
                Child = new ItemsControl { ItemsSource = new[] { row }, ItemTemplate = template },
            };
            Realize(host);

            var deleteButton = FindFirst<Button>(host);
            Assert.NotNull(deleteButton);
            Assert.Same(page.ViewModel.DeleteCommand, deleteButton.Command); // RelativeSource 祖先绑定
            Assert.Same(row, deleteButton.CommandParameter);

            var corpCodeGrid = FindFirst<Grid>(host);
            Assert.NotNull(corpCodeGrid);
            var clickBinding = corpCodeGrid.InputBindings.OfType<MouseBinding>().FirstOrDefault();
            Assert.NotNull(clickBinding);
            Assert.Same(page.ViewModel.CopyCorpCodeCommand, clickBinding.Command);
            Assert.Same(row, clickBinding.CommandParameter);
        });
    }

    [Fact]
    public void 通知测试面板_按钮绑定到发送命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var panel = new NotificationTestPanel
            {
                DataContext = new NotificationTestViewModel(
                    _ => { }, (_, _, _) => { }, (_, _) => new NoopDisposable()),
            };
            Realize(panel);

            var button = FindFirst<Button>(panel);

            Assert.NotNull(button);
            Assert.NotNull(button.Command);          // {Binding SendCommand} 已解析
            Assert.NotNull(button.CommandParameter); // 每个按钮都带演示 ID
        });
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose() { }
    }
}
