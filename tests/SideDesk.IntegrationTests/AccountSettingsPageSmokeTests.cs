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
/// 账户页的加载冒烟（[UI-2] #72 Stage 4d 第十一批；集成工程，理由见
/// <see cref="DeveloperSettingsPageSmokeTests"/> 的类注释：单元工程有「测试进程无 WPF Application」硬前提）。
/// <para>
/// 本批专门验证：① 登录状态区的文本 / 按钮命令与可用性绑定；② 云同步与加密同步两个开关的双向绑定；
/// ③ 昵称展示态与编辑态的显隐切换（由 XAML 触发器实现，整改前是 MouseEnter/Leave 改画刷）；
/// ④ 头像与昵称的鼠标命令绑定；⑤ 昵称输入框的回车 / Esc 命令；⑥ 备份区命令与「恢复」菜单项的命令绑定。
/// 断言前先 Measure/Arrange 让视觉树成形；ContextMenu 只查绑定路径，不真的打开（避免无窗口环境弹 Popup）。
/// </para>
/// </summary>
[Trait("Category", "Integration")]
public class AccountSettingsPageSmokeTests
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

    private static T? Ancestor<T>(DependencyObject start) where T : DependencyObject
    {
        var cur = VisualTreeHelper.GetParent(start);
        while (cur != null)
        {
            if (cur is T hit) return hit;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static string PathOf(DependencyObject target, DependencyProperty property)
        => BindingOperations.GetBinding(target, property)?.Path.Path ?? "";

    [Fact]
    public void 账户页_能加载并挂上ViewModel()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            Assert.NotNull(page.ViewModel);
            Assert.NotNull(page.Content);
            Assert.NotNull(page.ViewModel.AccountActionCommand);
            Assert.NotNull(page.ViewModel.SyncNowCommand);
            Assert.NotNull(page.ViewModel.RestoreSettingsCommand);
            Assert.NotNull(page.ViewModel.BackupCommand);
            Assert.NotNull(page.ViewModel.PickAvatarCommand);
            Assert.NotNull(page.ViewModel.OpenUserConsoleCommand);
        });
    }

    [Fact]
    public void 登录状态区_文本与主按钮绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            // 主按钮：内容 / 命令 / 可用性三处绑定
            var actionBtn = Collect<Button>(page)
                .Single(b => PathOf(b, ContentControl.ContentProperty) == nameof(AccountSettingsViewModel.ActionButtonText));
            Assert.Same(page.ViewModel.AccountActionCommand, actionBtn.Command);
            Assert.Equal(nameof(AccountSettingsViewModel.ActionEnabled), PathOf(actionBtn, UIElement.IsEnabledProperty));

            var texts = Collect<TextBlock>(page).Select(t => PathOf(t, TextBlock.TextProperty)).ToList();
            Assert.Contains(nameof(AccountSettingsViewModel.StatusText), texts);
            Assert.Contains(nameof(AccountSettingsViewModel.SubText), texts);
            Assert.Contains(nameof(AccountSettingsViewModel.CloudSyncStatusText), texts);
            Assert.Contains(nameof(AccountSettingsViewModel.BackupStatusText), texts);
        });
    }

    [Fact]
    public void 云同步与加密两个开关_双向绑定且可用性绑定()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            var toggles = Collect<CheckBox>(page);
            Assert.Equal(2, toggles.Count);

            var cloud = toggles.Single(t => PathOf(t, ToggleButton.IsCheckedProperty) == nameof(AccountSettingsViewModel.CloudSyncOn));
            var cloudBinding = BindingOperations.GetBinding(cloud, ToggleButton.IsCheckedProperty)!;
            Assert.Equal(BindingMode.TwoWay, cloudBinding.Mode);
            Assert.Equal(nameof(AccountSettingsViewModel.CloudSyncSwitchEnabled), PathOf(cloud, UIElement.IsEnabledProperty));

            var encrypt = toggles.Single(t => PathOf(t, ToggleButton.IsCheckedProperty) == nameof(AccountSettingsViewModel.EncryptSyncOn));
            Assert.Equal(BindingMode.TwoWay, BindingOperations.GetBinding(encrypt, ToggleButton.IsCheckedProperty)!.Mode);
            Assert.Equal(nameof(AccountSettingsViewModel.EncryptSyncEnabled), PathOf(encrypt, UIElement.IsEnabledProperty));
        });
    }

    [Fact]
    public void 头像与昵称_鼠标命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            var borders = Collect<Border>(page)
                .Where(b => b.InputBindings.OfType<MouseBinding>().Any())
                .ToList();
            Assert.Equal(2, borders.Count);

            var avatar = borders.Single(b => b.Child is Grid);
            Assert.Same(page.ViewModel.PickAvatarCommand, avatar.InputBindings.OfType<MouseBinding>().Single().Command);

            var nickname = borders.Single(b => b.Child is DockPanel);
            Assert.Same(page.ViewModel.BeginEditNicknameCommand, nickname.InputBindings.OfType<MouseBinding>().Single().Command);
        });
    }

    [Fact]
    public void 昵称编辑态_切换两处显隐()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            var box = Collect<TextBox>(page).Single();
            var editHost = Ancestor<DockPanel>(box);
            Assert.NotNull(editHost);
            var displayBorder = Collect<Border>(page)
                .Single(b => b.InputBindings.OfType<MouseBinding>().Any() && b.Child is DockPanel);

            Assert.Equal(Visibility.Collapsed, editHost!.Visibility);       // 初始为展示态
            Assert.Equal(Visibility.Visible, displayBorder.Visibility);

            page.ViewModel.BeginEditNicknameCommand.Execute(null);
            Realize(page);

            Assert.Equal(Visibility.Visible, editHost.Visibility);          // 进入编辑态
            Assert.Equal(Visibility.Collapsed, displayBorder.Visibility);
        });
    }

    [Fact]
    public void 昵称输入框_回车保存与Esc取消()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            var box = Collect<TextBox>(page).Single();
            var keys = box.InputBindings.OfType<KeyBinding>().ToList();
            Assert.Equal(2, keys.Count);
            Assert.Same(page.ViewModel.SaveNicknameCommand, keys.Single(k => k.Key == Key.Enter).Command);
            Assert.Same(page.ViewModel.CancelNicknameCommand, keys.Single(k => k.Key == Key.Escape).Command);
        });
    }

    [Fact]
    public void 备份区_按钮与恢复菜单命令绑定到位()
    {
        Sta(() =>
        {
            EnsureThemeResources();

            var page = new AccountSettingsPage();
            Realize(page);

            // 备份 / 导出两个按钮（按命令绑定路径识别；它们的 Content 是本地化扩展而非绑定）
            var commands = Collect<Button>(page).Select(b => PathOf(b, Button.CommandProperty)).ToList();
            Assert.Contains(nameof(AccountSettingsViewModel.BackupCommand), commands);
            Assert.Contains(nameof(AccountSettingsViewModel.ExportConfigCommand), commands);

            // 「恢复」下拉的菜单项：命令绑 VM，菜单 DataContext 经 PlacementTarget.Tag 传递
            var restoreBtn = (Button)page.FindName("restoreBtn")!;
            Assert.NotNull(restoreBtn.ContextMenu);
            var items = restoreBtn.ContextMenu!.Items.OfType<MenuItem>().ToList();
            Assert.Equal(2, items.Count);
            Assert.Equal(nameof(AccountSettingsViewModel.RestoreLastBackupCommand), PathOf(items[0], MenuItem.CommandProperty));
            Assert.Equal(nameof(AccountSettingsViewModel.RestoreLastBackupEnabled), PathOf(items[0], UIElement.IsEnabledProperty));
            Assert.Equal(nameof(AccountSettingsViewModel.RestoreFromFileCommand), PathOf(items[1], MenuItem.CommandProperty));
        });
    }
}
