using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using SideDesk.Controls;
using SideDesk.UI;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 添加卡片对话框按钮内容缺陷（#897）回归：BuildCardButton 构建了 图标+名称 的 content，
/// 却漏赋值 btn.Content，ControlTemplate 的 ContentPresenter 无内容可呈现 → 整屏空按钮壳。
/// 钉住：每个卡片按钮 Content 非空，且为 图标(Path)+名称(TextBlock) 两子元素的 StackPanel。
/// WPF 元素线程亲和：建/断言同在一个 STA 线程（DataDashboardHoverRegressionTests 同款）。
/// </summary>
public class AddCardDialogRegressionTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw error;
    }

    /// <summary>逻辑树深度遍历（不依赖布局/命名字段，跨程序集可测）</summary>
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject d) continue;
            yield return d;
            foreach (var sub in Descendants(d)) yield return sub;
        }
    }

    [Fact]
    public void 添加卡片按钮_内容非空_含图标与名称()
    {
        Sta(() =>
        {
            var entry = new CardEntry("edit", "便签", () => { });
            var categories = new List<CardCategory> { new("基础卡片", new[] { entry }) };
            var dialog = new AddCardDialog(categories);   // 不 Show：避免 DWM/ HWND，仅验逻辑树

            var buttons = Descendants(dialog).OfType<Button>().ToList();
            Assert.Single(buttons);
            var content = Assert.IsType<StackPanel>(buttons[0].Content);   // 修复前 Content=null → 红
            Assert.Equal(2, content.Children.Count);                       // 图标 + 名称
            Assert.IsAssignableFrom<Path>(content.Children[0]);
            var label = Assert.IsType<TextBlock>(content.Children[1]);
            Assert.Equal("便签", label.Text);
        });
    }

    [Theory]
    [InlineData("nativePanel.addDataBlock")]
    [InlineData("common.plugins")]
    public void 添加卡片的三级子菜单展开_不会重建父菜单(string childKey)
    {
        Sta(() =>
        {
            // 绕过面板构造函数，避免安装键鼠钩子及加载用户配置；只验证实际事件处理器。
            var panel = (NativeModePanel)RuntimeHelpers.GetUninitializedObject(typeof(NativeModePanel));
            var menu = new MenuItem();
            panel.PopulateAddModuleMenu(menu);
            var child = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Framework.Lang.T(childKey)));
            var before = menu.Items.Cast<object>().ToArray();
            var handler = typeof(NativeModePanel).GetMethod("AddModuleMenu_SubmenuOpened",
                BindingFlags.Instance | BindingFlags.NonPublic)!;

            handler.Invoke(panel, new object[] { menu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, child) });

            Assert.Equal(before, menu.Items.Cast<object>().ToArray());

            handler.Invoke(panel, new object[] { menu, new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, menu) });
            Assert.NotSame(before[0], menu.Items[0]);
        });
    }
}
