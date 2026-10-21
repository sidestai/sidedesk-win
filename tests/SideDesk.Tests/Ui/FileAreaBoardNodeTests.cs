using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 文件区卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第十五批）。钉住：
/// ① 空态（拖拽区 + 提示，且**没有**列表边框）与非空态（列表边框 + 容器，且**没有**拖拽区）；
/// ② 列表布局的行结构（右侧删除/打开钮、图标名面板、目录项的 <c>__folder__</c> 标记）与别名优先的显示名；
/// ③ 图标布局的大/小图标两档尺寸与名称行高；④ 编辑模式的删除钮仅在编辑模式构造；
/// ⑤ 云图标（三档尺寸 + 右下角云标记）与云提示；⑥ 两个纯函数（显示名 / 云提示）；
/// ⑦ 数据源四个槽位；⑧ 真卡片端到端。
///
/// <para><b>两种布局的差异是契约</b>：点击动作（宿主侧）与拖拽高亮方式（整项透明度 vs 悬停底色）
/// 都按 <c>Row.IsIconLayout</c> 分支 —— 这里钉住该标记与两种布局的结构差异。</para>
/// </summary>
public class FileAreaBoardNodeTests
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

    private static void Raise(UIElement target, RoutedEvent evt)
        => target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = evt });

    private static FileAreaItem Item(string name, bool folder = false, int addedOrder = 0, string? alias = null,
        bool cloud = false)
        => new()
        {
            Path = @"C:\tmp\" + name,
            Name = name,
            Alias = alias,
            IsFolder = folder,
            IsCloudFile = cloud,
            CloudSpaceName = cloud ? "百度网盘" : null,
            CloudFileId = cloud ? "cid-1" : null,
            AddedAt = new DateTime(2026, 1, 1).AddMinutes(addedOrder),
        };

    private static node_result NodeOf(UIElement el)
        => new((Grid)el, (FileAreaBoardNode)((FrameworkElement)el).Tag);

    private sealed record node_result(Grid Root, FileAreaBoardNode Node);

    [Fact]
    public void 空态_拖拽区与提示_且无列表边框()
    {
        Sta(() =>
        {
            var (_, node) = NodeOf(FileAreaBoardNode.Create(new List<FileAreaItem>(), "List", 1, editMode: false));

            Assert.Empty(node.Rows);
            Assert.NotNull(node.DropZone);
            Assert.Null(node.ListBorder);
            Assert.Null(node.ListContainer);
            Assert.NotNull(node.EmptyTip);
            Assert.Equal(Lang.T("nativePanel.dragFilesHere"), node.EmptyTip!.Text);
            Assert.Same(node.EmptyTip, node.DropZone!.Child);
            Assert.Equal(40d, node.DropZone.MinHeight);
            Assert.True(node.DropZone.AllowDrop);
            Assert.IsNotType<SolidColorBrush>(node.DropZone.ReadLocalValue(Border.BorderBrushProperty));
        });
    }

    [Fact]
    public void 列表布局_行结构与钮与别名显示_且按加入时间倒序()
    {
        Sta(() =>
        {
            var items = new List<FileAreaItem>
            {
                Item("早的.txt", addedOrder: 1),
                Item("目录", folder: true, addedOrder: 2, alias: "别名目录"),
            };
            var (_, node) = NodeOf(FileAreaBoardNode.Create(items, "List", 1, editMode: true));

            Assert.Null(node.DropZone);
            Assert.NotNull(node.ListBorder);
            Assert.Equal(2, node.Rows.Count);

            // 倒序：后加入的目录在前
            Assert.Equal("目录", node.Rows[0].Item.Name);
            Assert.Equal("早的.txt", node.Rows[1].Item.Name);

            // 别名优先显示
            Assert.Equal("别名目录", node.Rows[0].Name.Text);
            Assert.Equal("早的.txt", node.Rows[1].Name.Text);

            var rowPanel = Assert.IsType<DockPanel>(node.Rows[0].Element);
            Assert.False(node.Rows[0].IsIconLayout);
            Assert.Equal("__folder__", rowPanel.Tag);          // 宿主落点判定按这个标记识别目录项
            Assert.Equal(2d, rowPanel.Margin.Top);

            // 编辑模式：删除钮与打开钮都在（右侧停靠）
            Assert.NotNull(node.Rows[0].DeleteButton);
            Assert.NotNull(node.Rows[0].OpenButton);
            Assert.Equal(Dock.Right, DockPanel.GetDock(node.Rows[0].DeleteButton!));
            Assert.Equal(Dock.Right, DockPanel.GetDock(node.Rows[0].OpenButton!));
            Assert.Equal(Visibility.Collapsed, node.Rows[0].DeleteButton!.Visibility);   // 悬停才显形

            // 非编辑模式：删除钮仍**构造**（旧实现如此）但从不显形 —— hover 也不显
            var (_, plain) = NodeOf(FileAreaBoardNode.Create(items, "List", 1, editMode: false));
            Assert.NotNull(plain.Rows[0].DeleteButton);
            Assert.Equal(Visibility.Collapsed, plain.Rows[0].DeleteButton!.Visibility);
            Raise(plain.Rows[0].Element, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Collapsed, plain.Rows[0].DeleteButton!.Visibility);
            Assert.Equal(Visibility.Visible, plain.Rows[0].OpenButton!.Visibility);   // 只显打开钮
        });
    }

    [Fact]
    public void 图标布局_大小两档尺寸与名称行高()
    {
        Sta(() =>
        {
            var items = new List<FileAreaItem> { Item("甲.txt") };

            var (_, large) = NodeOf(FileAreaBoardNode.Create(items, "LargeIcons", 2, editMode: false));
            var largeStack = Assert.IsType<StackPanel>(large.Rows[0].Element);
            Assert.True(large.Rows[0].IsIconLayout);
            Assert.Equal(new Thickness(4), largeStack.Margin);
            // 图标自 #787 起优先随包位图（System.Windows.Controls.Image），缺图才回退矢量 Path；
            // 两种形态都必须按传入尺寸给 Width——这里断言的是尺寸契约，不是实现形态
            var largeIcon = Assert.IsAssignableFrom<FrameworkElement>(
                Assert.IsType<Grid>(largeStack.Children[0]).Children[0]);
            Assert.Equal(48d, largeIcon.Width);
            Assert.Equal(32d, large.Rows[0].Name.MaxHeight);
            Assert.Equal(TextAlignment.Center, large.Rows[0].Name.TextAlignment);

            var (_, small) = NodeOf(FileAreaBoardNode.Create(items, "SmallIcons", 2, editMode: false));
            var smallStack = Assert.IsType<StackPanel>(small.Rows[0].Element);
            var smallIcon = Assert.IsAssignableFrom<FrameworkElement>(
                Assert.IsType<Grid>(smallStack.Children[0]).Children[0]);
            Assert.Equal(28d, smallIcon.Width);
            Assert.Equal(16d, small.Rows[0].Name.MaxHeight);
        });
    }

    [Fact]
    public void 图标布局_编辑模式删除钮叠在图标上且初始隐藏()
    {
        Sta(() =>
        {
            var items = new List<FileAreaItem> { Item("甲.txt"), Item("目录", folder: true) };
            var (_, node) = NodeOf(FileAreaBoardNode.Create(items, "LargeIcons", 1, editMode: true));

            var iconHolder = Assert.IsType<Grid>(Assert.IsType<StackPanel>(node.Rows[0].Element).Children[0]);
            Assert.Equal(2, iconHolder.Children.Count);        // 图标 + 删除宿主
            Assert.NotNull(node.Rows[0].DeleteButton);
            // 删除宿主（圆角 Radius(8) 的 Border）叠在图标上，负责把红色按钮裁成圆角；
            // 悬停切的是**按钮自身**的可见性（与列表布局同款）——
            // 修 issue 253 之前，旧实现把初始 Collapsed 留在按钮上而悬停切 Border，删除钮永远看不见。
            var deleteHost = Assert.IsType<Border>(iconHolder.Children[1]);
            Assert.Equal(8d, deleteHost.CornerRadius.TopLeft);
            Assert.Equal(Visibility.Visible, deleteHost.Visibility);                     // 恒可见，只作裁剪
            Assert.Equal(Visibility.Collapsed, node.Rows[0].DeleteButton!.Visibility);   // 初始隐藏

            // 悬停显形、离开隐藏
            Raise(node.Rows[0].Element, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Visible, node.Rows[0].DeleteButton!.Visibility);
            Raise(node.Rows[0].Element, UIElement.MouseLeaveEvent);
            Assert.Equal(Visibility.Collapsed, node.Rows[0].DeleteButton!.Visibility);
            Assert.Equal("✕", node.Rows[0].DeleteButton!.Content);
            Assert.Null(node.Rows[0].OpenButton);              // 图标布局没有打开钮

            // 目录项带 __folder__ 标记（列表布局与图标布局同款）
            Assert.Equal("__folder__", ((StackPanel)node.Rows[1].Element).Tag);
            Assert.Null(((StackPanel)node.Rows[0].Element).Tag);
        });
    }

    [Fact]
    public void 云项_图标叠加云标记且提示走云文案()
    {
        Sta(() =>
        {
            var items = new List<FileAreaItem> { Item("云档", cloud: true) };
            var (_, node) = NodeOf(FileAreaBoardNode.Create(items, "List", 1, editMode: false));

            Assert.NotNull(node.Rows[0].CloudIcon);
            Assert.Same(node.Rows[0].CloudIcon, node.Rows[0].Element is DockPanel
                ? ((DockPanel)node.Rows[0].Element).Children.OfType<StackPanel>().First().Children[0]
                : null);
            Assert.Contains("百度网盘", (string)node.Rows[0].Name.ToolTip!);
            Assert.Contains("cid-1", (string)node.Rows[0].Name.ToolTip!);

            // 云**目录**自 #787 起用自带云语义的 folder-cloud 位图，不再叠加云标记——
            // 只有**云文件**才「类型图标 + 右下角云标记」。两条各自断言，防止语义回退成旧行为
            var dirGrid = FileAreaBoardNode.CloudIcon(Item("云目录", folder: true, cloud: true), 28);
            var dirIcon = Assert.IsAssignableFrom<FrameworkElement>(dirGrid.Children[0]);
            Assert.Equal(28d, dirIcon.Width);
            Assert.Single(dirGrid.Children);   // 目录不叠云标

            // 云文件：基础图标 + 云标记，标记取 0.45 倍且不低于 8
            var fileGrid = FileAreaBoardNode.CloudIcon(Item("云.txt", cloud: true), 28);
            var fileIcon = Assert.IsAssignableFrom<FrameworkElement>(fileGrid.Children[0]);
            var mark = Assert.IsType<System.Windows.Shapes.Path>(fileGrid.Children[1]);
            Assert.Equal(28d, fileIcon.Width);
            Assert.Equal(Math.Max(8, 28 * 0.45), mark.Width, 3);
            Assert.Equal(HorizontalAlignment.Right, mark.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Bottom, mark.VerticalAlignment);
        });
    }

    [Fact]
    public void 纯函数_显示名与云提示()
    {
        Assert.Equal("原名.txt", FileAreaBoardNode.DisplayName(Item("原名.txt")));
        Assert.Equal("别名", FileAreaBoardNode.DisplayName(Item("原名.txt", alias: "别名")));
        Assert.Equal("原名.txt", FileAreaBoardNode.DisplayName(Item("原名.txt", alias: "   ")));   // 空别名回退

        var noSpace = Item("x");
        noSpace.CloudFileId = "id9";
        Assert.Contains(Lang.T("cloudDrive.networkFile"), FileAreaBoardNode.CloudToolTip(noSpace));
        Assert.Contains("id9", FileAreaBoardNode.CloudToolTip(noSpace));

        var withUrl = Item("y");
        withUrl.CloudUrl = "https://example.invalid/a";
        Assert.Contains("https://example.invalid/a", FileAreaBoardNode.CloudToolTip(withUrl));
    }

    [Fact]
    public void 数据源_四个槽位()
    {
        var item = new PanelItem
        {
            FileItems = new List<FileAreaItem> { Item("甲") },
            FileAreaLayout = "SmallIcons",
            FileAreaColumns = 3
        };

        var src = new FileAreaSource(item, editMode: true);
        Assert.True(src.TryGet("fileArea.items", out var v));
        Assert.Same(item.FileItems, v);
        Assert.True(src.TryGet("fileArea.layout", out var l));
        Assert.Equal("SmallIcons", l);
        Assert.True(src.TryGet("fileArea.columns", out var c));
        Assert.Equal("3", c);
        Assert.True(src.TryGet("fileArea.editMode", out var e));
        Assert.Equal("true", e);
        Assert.True(src.TryGet("fileArea.title", out var t));
        Assert.Equal(item.Title, t);            // Popup 的 label 用它
        Assert.False(src.TryGet("fa.nope", out _));

        // 列表为 null 时给空表，不抛
        var src2 = new FileAreaSource(new PanelItem(), editMode: false);
        Assert.True(src2.TryGet("fileArea.items", out var v2));
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<FileAreaItem>>(v2));
    }

    [Fact]
    public void Popup布局_触发按钮与浮层结构()
    {
        Sta(() =>
        {
            var items = new List<FileAreaItem> { Item("早的.txt", addedOrder: 1), Item("目录", folder: true, addedOrder: 2) };
            var (host, node) = NodeOf(FileAreaBoardNode.Create(items, "Popup", 1, editMode: false, title: "📁 文件区"));

            // 触发按钮：竖排（大图标 + 「标题（项数）」），label 去掉了开头 emoji
            var trigger = Assert.IsType<Button>(host.Children[0]);
            Assert.Same(trigger, node.TriggerButton);
            var content = Assert.IsType<StackPanel>(trigger.Content);
            Assert.Equal(Orientation.Vertical, content.Orientation);
            var icon = Assert.IsType<System.Windows.Shapes.Path>(content.Children[0]);
            var label = Assert.IsType<Emoji.Wpf.TextBlock>(content.Children[1]);
            // 触发按钮用 hero 档；测试环境没有 Application，UiTokens.Font 会回落默认值，故与它自身对齐断言
            Assert.Equal(SideDesk.UI.Yaml.UiTokens.Font("hero"), icon.Width);
            Assert.Equal("文件区（2）", label.Text);
            Assert.Equal(new Thickness(2), trigger.Margin);

            // 浮层：定位到触发按钮、失焦即关、透明
            var popup = Assert.IsType<Popup>(node.Popup);
            Assert.Same(trigger, popup.PlacementTarget);
            Assert.Equal(PlacementMode.Bottom, popup.Placement);
            Assert.False(popup.StaysOpen);
            Assert.True(popup.AllowsTransparency);

            // 浮层边框：圆角 Radius(6)、最小宽度 190、底色与边色是资源引用
            var border = Assert.IsType<Border>(node.PopupBorder);
            Assert.Same(border, popup.Child);
            Assert.Equal(6d, border.CornerRadius.TopLeft);
            Assert.Equal(190d, border.MinWidth);
            Assert.Equal(new Thickness(4), border.Padding);
            Assert.IsNotType<SolidColorBrush>(border.ReadLocalValue(Border.BackgroundProperty));
            Assert.IsNotType<SolidColorBrush>(border.ReadLocalValue(Border.BorderBrushProperty));

            // 行原语：与 items 按 AddedAt 倒序同序；浮层容器里就是这些行
            Assert.Equal(2, node.PopupRows.Count);
            Assert.Equal("目录", node.PopupRows[0].Item.Name);
            Assert.Equal("早的.txt", node.PopupRows[1].Item.Name);
            var stack = Assert.IsType<StackPanel>(node.PopupStack);
            Assert.Same(node.PopupRows[0].Element, stack.Children[0]);
            Assert.Same(node.PopupRows[1].Element, stack.Children[1]);

            // 点击开关浮层（节点内建；级联与失焦关闭交给 StaysOpen=false）
            Assert.False(popup.IsOpen);
            Raise(trigger, System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
            Assert.True(popup.IsOpen);
            Raise(trigger, System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
            Assert.False(popup.IsOpen);

            // Popup 布局不出现在三种列表布局的通道里
            Assert.Null(node.DropZone);
            Assert.Null(node.ListBorder);
            Assert.Empty(node.Rows);
        });
    }

    [Fact]
    public void Popup行_结构与悬停高亮()
    {
        Sta(() =>
        {
            var items = new List<FileAreaItem> { Item("甲.txt", addedOrder: 1), Item("云档", addedOrder: 2, cloud: true) };
            var (_, node) = NodeOf(FileAreaBoardNode.Create(items, "Popup", 1, editMode: false, title: "文件区"));

            // 第一行（云档，AddedAt 靠后故在前）：圆角行 + 横排（云图标 + 名称）
            var row = node.PopupRows[0].Element;
            Assert.True(node.PopupRows[0].IsCloud);
            Assert.NotNull(node.PopupRows[0].CloudIcon);
            Assert.Equal(new Thickness(8, 5, 8, 5), row.Padding);
            Assert.Equal(4d, row.CornerRadius.TopLeft);
            Assert.Same(Brushes.Transparent, row.Background);
            var sp = Assert.IsType<StackPanel>(row.Child);
            Assert.Equal(Orientation.Horizontal, sp.Orientation);
            var name = Assert.IsType<Emoji.Wpf.TextBlock>(sp.Children[1]);
            Assert.Equal("云档", name.Text);                    // Popup 行用原始名称（不走别名）
            Assert.Contains("百度网盘", (string)name.ToolTip!);  // 云项提示走云文案
            Assert.Same(node.PopupRows[0].CloudIcon, sp.Children[0]);

            // 悬停高亮：进入改为资源引用（悬停底），离开回到透明
            Raise(row, UIElement.MouseEnterEvent);
            Assert.IsNotType<SolidColorBrush>(row.ReadLocalValue(Border.BackgroundProperty));
            Raise(row, UIElement.MouseLeaveEvent);
            Assert.Same(Brushes.Transparent, row.Background);

            // 非云行的提示是文件路径
            var lastRow = Assert.IsType<Border>(node.PopupRows[1].Element);
            var lastSp = Assert.IsType<StackPanel>(lastRow.Child);
            Assert.Equal(@"C:\tmp\甲.txt", ((Emoji.Wpf.TextBlock)lastSp.Children[1]).ToolTip);
        });
    }

    [Fact]
    public void 标题去emoji_纯函数()
    {
        Assert.Equal("文件区", FileAreaBoardNode.StripLeadingEmoji("📁 文件区"));
        Assert.Equal("文件区", FileAreaBoardNode.StripLeadingEmoji("📁文件区"));
        Assert.Equal("待办", FileAreaBoardNode.StripLeadingEmoji("✅ 待办"));
        Assert.Equal("纯文本", FileAreaBoardNode.StripLeadingEmoji("纯文本"));
        Assert.Equal("", FileAreaBoardNode.StripLeadingEmoji(""));
        Assert.Equal("", FileAreaBoardNode.StripLeadingEmoji("📁 "));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出两态()
    {
        Sta(() =>
        {
            // 空列表 + 列表布局 → 空态拖拽区
            var emptyItem = new PanelItem();
            var empty = UiCardHost.Build("file-area", new FileAreaSource(emptyItem, false), null, out var r1);
            Assert.True(empty != null, $"文件区卡没通过校验或渲染：{r1}");
            var emptyNode = Assert.IsType<FileAreaBoardNode>(((FrameworkElement)empty!.Element).Tag);
            Assert.Empty(emptyNode.Rows);
            Assert.NotNull(emptyNode.DropZone);
            Assert.Equal(Lang.T("nativePanel.fileArea"),
                UiCardHost.ResolveTitle(empty.Document, new FileAreaSource(emptyItem, false)));

            // 有项 + 图标布局 + 编辑模式 → 图标项与删除钮
            var item = new PanelItem
            {
                FileItems = new List<FileAreaItem> { Item("甲.txt"), Item("目录", folder: true) },
                FileAreaLayout = "LargeIcons",
                FileAreaColumns = 2
            };
            var view = UiCardHost.Build("file-area", new FileAreaSource(item, editMode: true), null, out var r2);
            Assert.True(view != null, r2);
            var node = Assert.IsType<FileAreaBoardNode>(((FrameworkElement)view!.Element).Tag);
            Assert.Equal(2, node.Rows.Count);
            Assert.True(node.Rows[0].IsIconLayout);
            Assert.NotNull(node.Rows[0].DeleteButton);
            Assert.NotNull(node.ListBorder);
            Assert.Null(node.DropZone);
        });
    }
}
