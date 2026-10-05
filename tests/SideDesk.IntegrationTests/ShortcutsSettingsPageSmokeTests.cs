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
/// 快捷键页的加载冒烟（[UI-2] #72 Stage 4d 第十四批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 两个开关的双向绑定；② 两个热键录制框的文本绑定与「总开关联动可用性」；
/// ③ 识别引擎与出字位置两个下拉的绑定；④ 回改上限框的绑定与「仅 inject 档可编辑」；
/// ⑤ 页面标题与说明文本。热键录制的按键判定在 VM 单测里覆盖，这里只验绑定。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class ShortcutsSettingsPageSmokeTests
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

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    [Fact]
    public void 快捷键页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ShortcutsSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotEmpty(page.ViewModel.EngineOptions);
            Assert.NotEmpty(page.ViewModel.OutputModeOptions);
            Assert.Equal(4, page.ViewModel.EngineOptions.Count);
            Assert.Equal(2, page.ViewModel.OutputModeOptions.Count);
        });
    }

    [Fact]
    public void 两个开关_双向绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ShortcutsSettingsPage();
            Realize(page);

            var checks = Collect<CheckBox>(page).ToList();
            Assert.Equal(2, checks.Count);

            var windowSwitch = checks.Single(c => PathOf(c, ToggleButton.IsCheckedProperty) == nameof(ShortcutsSettingsViewModel.WindowSwitchHotkeyOn));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(windowSwitch, ToggleButton.IsCheckedProperty)!.Mode);

            var voiceSwitch = checks.Single(c => PathOf(c, ToggleButton.IsCheckedProperty) == nameof(ShortcutsSettingsViewModel.VoiceInputHotkeyOn));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(voiceSwitch, ToggleButton.IsCheckedProperty)!.Mode);
        });
    }

    [Fact]
    public void 两个热键框_文本与可用性绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ShortcutsSettingsPage();
            Realize(page);

            var boxes = Collect<TextBox>(page);
            var start = boxes.Single(t => PathOf(t, TextBox.TextProperty) == nameof(ShortcutsSettingsViewModel.StartHotkeyText));
            var stop = boxes.Single(t => PathOf(t, TextBox.TextProperty) == nameof(ShortcutsSettingsViewModel.StopHotkeyText));

            Assert.True(start.IsReadOnly);
            Assert.True(stop.IsReadOnly);
            Assert.Equal(nameof(ShortcutsSettingsViewModel.VoiceHotkeyBoxesEnabled), PathOf(start, UIElement.IsEnabledProperty));
            Assert.Equal(nameof(ShortcutsSettingsViewModel.VoiceHotkeyBoxesEnabled), PathOf(stop, UIElement.IsEnabledProperty));
        });
    }

    [Fact]
    public void 引擎与出字位置两个下拉_绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ShortcutsSettingsPage();
            Realize(page);

            var combos = Collect<ComboBox>(page).ToList();
            Assert.Equal(2, combos.Count);

            var engine = combos.Single(c => PathOf(c, ItemsControl.ItemsSourceProperty) == nameof(ShortcutsSettingsViewModel.EngineOptions));
            Assert.Equal(nameof(ShortcutsSettingsViewModel.VoiceEngineIndex), PathOf(engine, Selector.SelectedIndexProperty));

            var mode = combos.Single(c => PathOf(c, ItemsControl.ItemsSourceProperty) == nameof(ShortcutsSettingsViewModel.OutputModeOptions));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(mode, Selector.SelectedIndexProperty)!.Mode);
        });
    }

    [Fact]
    public void 回改上限框_绑定与仅inject可编辑()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ShortcutsSettingsPage();
            Realize(page);

            var box = Collect<TextBox>(page)
                .Single(t => PathOf(t, TextBox.TextProperty) == nameof(ShortcutsSettingsViewModel.InjectRetractText));
            Assert.Equal(nameof(ShortcutsSettingsViewModel.InjectRetractEnabled), PathOf(box, UIElement.IsEnabledProperty));
        });
    }

    [Fact]
    public void 标题与说明文本_存在()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new ShortcutsSettingsPage();
            Realize(page);

            var texts = Collect<TextBlock>(page).Select(t => t.Text).ToList();
            Assert.Contains(SideDesk.Framework.Lang.T("common.hotkeys"), texts);
            Assert.Contains(SideDesk.Framework.Lang.T("settings.globalHotkeyConfiguration"), texts);
            Assert.Contains(SideDesk.Framework.Lang.T("settings.aiVoiceInputHotkeys"), texts);
        });
    }
}
