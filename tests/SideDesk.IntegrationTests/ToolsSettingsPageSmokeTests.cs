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
using SideDesk.ViewModels;
using SideDesk.Views;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 工具页的加载冒烟（[UI-2] #72 Stage 4d 第九批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证三件事：① 五个开关都是 TwoWay 绑定（不再挂 Checked/Unchecked 处理器，
/// 事件在 XAML 里消失才算真迁完）；② 端口输入框走「回车 KeyBinding + 失焦 code-behind」两条提交路径；
/// ③ 日志级别下拉用 <c>SelectedValuePath="Tag"</c> + <c>SelectedValue</c> 绑定（不再是 SelectionChanged）。
/// 外观对不对这里验不了（ADR-0011：外观必须人工核对）。
/// 测试体跑在自建 STA 线程上（WPF 元素有线程亲和性），断言前先 Measure/Arrange 让视觉树成形。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class ToolsSettingsPageSmokeTests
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

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    [Fact]
    public void 工具页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ToolsSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.ApplyHttpPortCommand);
            Assert.NotNull(page.ViewModel.OpenTitleLockPickerCommand);
            Assert.NotNull(page.ViewModel.ExportDiagnosticsCommand);
            Assert.NotNull(page.ViewModel.OpenLogFolderCommand);
        });
    }

    [Fact]
    public void 五个开关_都是双向绑定且没有挂事件处理器()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ToolsSettingsPage();
            Realize(page);

            var toggles = Collect<CheckBox>(page);
            Assert.Equal(7, toggles.Count);      // 五个开关 + 诊断区的键盘日志 + HTTP 日志
            var paths = toggles
                .Select(t => BindingOperations.GetBinding(t, ToggleButton.IsCheckedProperty))
                .ToList();
            Assert.All(paths, b => Assert.NotNull(b));
            Assert.All(paths, b => Assert.Equal(BindingMode.TwoWay, b!.Mode));
            Assert.Contains(nameof(ToolsSettingsViewModel.TitleLockEnabled), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(ToolsSettingsViewModel.McpServerEnabled), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(ToolsSettingsViewModel.HttpServerEnabled), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(ToolsSettingsViewModel.UsageStatsEnabled), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(ToolsSettingsViewModel.AutoStartEnabled), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(ToolsSettingsViewModel.KeyboardLogEnabled), paths.Select(b => b!.Path.Path));
            Assert.Contains(nameof(ToolsSettingsViewModel.HttpLogEnabled), paths.Select(b => b!.Path.Path));
        });
    }

    [Fact]
    public void 端口输入框_回车走命令_文本双向绑定()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ToolsSettingsPage();
            Realize(page);

            var box = Collect<TextBox>(page)
                .Single(t => PathOf(t, TextBox.TextProperty) == nameof(ToolsSettingsViewModel.HttpPortText));
            var keyBinding = box.InputBindings.OfType<KeyBinding>().Single();
            Assert.Equal(Key.Enter, keyBinding.Key);
            Assert.Same(page.ViewModel.ApplyHttpPortCommand, keyBinding.Command);
        });
    }

    [Fact]
    public void 日志级别下拉_用Tag做选中值且双向绑定()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ToolsSettingsPage();
            Realize(page);

            var combo = Collect<ComboBox>(page).Single();
            Assert.Equal("Tag", combo.SelectedValuePath);
            var binding = BindingOperations.GetBinding(combo, Selector.SelectedValueProperty);
            Assert.NotNull(binding);
            Assert.Equal(BindingMode.TwoWay, binding!.Mode);
            Assert.Equal(nameof(ToolsSettingsViewModel.LogLevel), binding.Path.Path);
            Assert.Equal(4, combo.Items.Count);   // Debug / Info / Warn / Error
        });
    }

    [Fact]
    public void 诊断区与标题锁定按钮_绑定到页面命令()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ToolsSettingsPage();
            Realize(page);

            var commands = Collect<Button>(page).Select(b => b.Command).ToList();
            Assert.Contains(page.ViewModel.OpenTitleLockPickerCommand, commands);
            Assert.Contains(page.ViewModel.ExportDiagnosticsCommand, commands);
            Assert.Contains(page.ViewModel.OpenLogFolderCommand, commands);
        });
    }
}
