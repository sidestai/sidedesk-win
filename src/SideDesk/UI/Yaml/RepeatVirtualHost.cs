using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// <c>Repeat</c> 声明 <c>virtualize</c> 时换装成的**项容器**（#657 批 2）。
///
/// <para><b>它省什么、不省什么（必须说清楚，别被名字骗）</b>：省的是<b>布局</b>——
/// 只有视口内的项会被 Measure/Arrange、并生成容器（<c>ItemContainerGenerator</c>），
/// 视口外的项在这一帧根本不存在容器。**不省构造**：<see cref="Add"/> 收的是渲染器
/// 已经建好的 <see cref="UIElement"/>，整棵元素树在声明求值时就已经物化了。
/// 真省构造要求把"声明 → 元素"改成"声明 → 数据模板 + 懒生成"，
/// 那是 DataTemplate 那条路（另一件事，本节点不承诺）。</para>
///
/// <para><b>为什么必须有界高度</b>：虚拟化靠"视口 + 滚动偏移"决定该实现哪几项。
/// 高度无界时容器会一次量完所有项，虚拟化退化成普通排列却多了一层间接 ——
/// 所以调用方只在声明了 <c>height</c> 时才换装（见 <c>UiRenderer.Repeat.cs</c>）。</para>
///
/// <para><b>自带内部 <c>ScrollViewer</c></b>：<c>ItemsControl</c> 的默认模板里没有滚动容器，
/// 而 <c>VirtualizingStackPanel</c> 只在 <c>CanContentScroll=true</c> 的 <c>ScrollViewer</c> 内
/// 才按项滚动并虚拟化。故这里用代码建一份最小模板（ScrollViewer + ItemsPresenter）。</para>
/// </summary>
internal sealed class RepeatVirtualHost
{
    private readonly ObservableCollection<UIElement> _items = new();

    internal RepeatVirtualHost(string orientation, double height)
    {
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));

        Host = new ItemsControl
        {
            ItemsSource = _items,
            Height = height,
            Template = new ControlTemplate(typeof(ItemsControl)) { VisualTree = scroll },
            ItemsPanel = PanelTemplate(orientation),
        };
        VirtualizingPanel.SetIsVirtualizing(Host, true);
        VirtualizingPanel.SetVirtualizationMode(Host, VirtualizationMode.Recycling);
    }

    /// <summary>换装后的容器（卡片里放的就是它）</summary>
    internal ItemsControl Host { get; }

    internal void Add(UIElement element) => _items.Add(element);

    internal void Clear() => _items.Clear();

    private static ItemsPanelTemplate PanelTemplate(string orientation)
    {
        var panel = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
        panel.SetValue(StackPanel.OrientationProperty,
            orientation == "horizontal" ? Orientation.Horizontal : Orientation.Vertical);
        return new ItemsPanelTemplate { VisualTree = panel };
    }
}
