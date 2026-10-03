using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 文件区卡片的宿主自绘节点（[UI-2] #72 Stage 4e 第十五批）：拖拽区与空态提示、列表边框与容器
/// （UniformGrid / StackPanel 由布局与列数决定），以及**图标布局**与**列表布局**两种项视觉
/// （图标、名称、编辑模式的删除钮与悬停显形、列表布局的打开钮）。
///
/// <para><b>边界</b>：项视觉在节点里；点击打开的**具体语义**（图标布局直接打开文件、列表布局用
/// 资源管理器定位文件）、右键菜单（本地 / 云）、拖拽事件（落点是否在目录项上、拖进目录的复制与
/// 云上传）、编辑模式的删除动作、云文件下载打开、模块菜单与布局/列数子菜单、别名与文件系统操作
/// 全在宿主 —— 节点经 <see cref="Rows"/> 暴露每项的 <c>Element</c>、按钮与云标记，宿主按位置接线。</para>
///
/// <para><b>两种布局的差异是刻意的</b>（旧实现如此，本批逐点保持）：图标布局的拖拽高亮用
/// **整项透明度**（0.6），列表布局用**悬停底色**；两者的「点击」动作也不同（见上）。因此行原语里的
/// <c>IsIconLayout</c> 必须由宿主用于分支，不能把两种布局当成「两段相似代码」合并。</para>
///
/// <para><b>本批不含 `Popup` 布局</b>：<c>FileAreaLayout == "Popup"</c> 的浮层（触发按钮 + 弹出项
/// 列表）自带级联与浮层定位，属纯宿主行为，仍留在主文件，留给下一批。</para>
///
/// <para><b>emoji 图标是存量，本批原样保留（零外观变化）</b>：文件夹 / 文件 / 云标记用的是 emoji
/// （旧实现如此），与既有节点的 <c>✕</c> 符号字形同属「存量图标形态」。红线 10（图标一律 SVG）
/// 的存量迁移在执行层面尚无先例、也没有通用矢量图标库，且换掉 emoji 会产生**可见的外观变化** ——
/// 已单独建 issue 252 记录并统一决策（含添加卡菜单的 22 处 emoji 图标）。矢量化由该 issue 决定后
/// 的批次执行，本批只搬视觉。</para>
///
/// <para>颜色与字号走 token（<c>border</c> / <c>text.main</c> / <c>text.muted</c> / <c>accent</c>、
/// <c>smallPlus</c>=12 / <c>small</c>=11 / <c>tiny</c>=10 / <c>large</c>=15）；删除钮的
/// <c>Brushes.IndianRed</c> / <c>Brushes.White</c> 与计时器、倒计时节点同款保留 —— 它们是画在实色
/// 圆形/方形上的固定前景与底色，不是随主题变化的语义色。</para>
/// </summary>
public sealed class FileAreaBoardNode
{
    /// <summary>行原语：与 <c>items</c> 按 AddedAt 倒序后同序（位置契约）。Element 挂点击/右键/目录拖拽；
    /// IsIconLayout 决定宿主在「点击打开」与「拖拽高亮」上的分支；DeleteButton / OpenButton / CloudIcon
    /// 供宿主挂动作与落点上传。列表布局的删除钮在**两种模式**下都构造（非编辑模式从不显形，与旧实现一致），
    /// 图标布局的删除钮只在编辑模式构造。</summary>
    private readonly List<(Panel Element, FileAreaItem Item, Emoji.Wpf.TextBlock Name, bool IsIconLayout,
        Button? DeleteButton, Button? OpenButton, Grid? CloudIcon)> _rows = new();

    private Border? _dropZone;
    private Border? _listBorder;
    private Panel? _listContainer;
    private Emoji.Wpf.TextBlock? _emptyTip;

    private FileAreaBoardNode() { }

    /// <summary>行原语（宿主 Wire 用），与 <c>items</c> 按 AddedAt 倒序后同序</summary>
    public IReadOnlyList<(Panel Element, FileAreaItem Item, Emoji.Wpf.TextBlock Name, bool IsIconLayout,
        Button? DeleteButton, Button? OpenButton, Grid? CloudIcon)> Rows => _rows;

    /// <summary>拖拽区（**仅在列表为空时**出现，承载空态提示；宿主挂 DragEnter / DragLeave / Drop）</summary>
    public Border? DropZone => _dropZone;

    /// <summary>列表边框（**仅在列表非空时**出现；宿主挂 DragEnter / DragOver / DragLeave / Drop）</summary>
    public Border? ListBorder => _listBorder;

    /// <summary>列表容器（宿主判定落点是否在某个目录项上，按它做相对坐标命中测试）</summary>
    public Panel? ListContainer => _listContainer;

    /// <summary>空态提示文本（无项时；宿主不需要它，暴露供测试与将来调整）</summary>
    public Emoji.Wpf.TextBlock? EmptyTip => _emptyTip;

    /// <summary>工厂：按项列表与布局建视觉。<paramref name="layout"/> 为 List / LargeIcons / SmallIcons。</summary>
    public static UIElement Create(IReadOnlyList<FileAreaItem> items, string layout, int columns, bool editMode)
    {
        var node = new FileAreaBoardNode();
        // 用 Grid 作内容容器，使其唯一子项（拖拽区 / 列表）在固定高度时可垂直撑满（旧实现注释）
        var container = new Grid();

        if (items.Count == 0)
        {
            // 空态：拖拽区承载提示（旧实现同款：MinHeight 40 / 下边距 5 / 1px 边 / Radius(3) / 透明底）
            var dropZone = new Border
            {
                MinHeight = 40,
                Margin = new Thickness(0, 0, 0, 5),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(3),
                AllowDrop = true,
                Background = Brushes.Transparent
            };
            UiTokens.SetBrush(dropZone, Border.BorderBrushProperty, "border");
            node._dropZone = dropZone;

            node._emptyTip = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.dragFilesHere"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 8),
                FontSize = UiTokens.Font("smallPlus"),   // 旧实现写死的 12
                Opacity = 0.6
            };
            UiTokens.SetBrush(node._emptyTip, TextBlock.ForegroundProperty, "text.muted");
            dropZone.Child = node._emptyTip;
            container.Children.Add(dropZone);
        }
        else
        {
            var listBorder = new Border
            {
                AllowDrop = true,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(3),
                Padding = new Thickness(4)
            };
            UiTokens.SetBrush(listBorder, Border.BorderBrushProperty, "border");
            node._listBorder = listBorder;

            var isIconLayout = layout == "LargeIcons" || layout == "SmallIcons";
            var cols = Math.Clamp(columns, 1, 4);
            // 图标布局一律分列（项撑满单元格并在其中居中）；列表布局仅在列数 > 1 时用 UniformGrid
            Panel listContainer = isIconLayout || cols > 1
                ? new UniformGrid { Columns = cols }
                : new StackPanel();
            listBorder.Child = listContainer;
            node._listContainer = listContainer;

            foreach (var fileItem in items.OrderByDescending(f => f.AddedAt))
                listContainer.Children.Add(isIconLayout
                    ? node.BuildIconItem(fileItem, layout == "LargeIcons", editMode)
                    : node.BuildListItem(fileItem, editMode));

            container.Children.Add(listBorder);
        }

        container.Tag = node;   // 宿主 Wire 阶段取回实例
        return container;
    }

    /// <summary>文件区项显示名：别名优先，未设别名回退原始文件名（原主文件 FileItemDisplayName）</summary>
    public static string DisplayName(FileAreaItem f) => string.IsNullOrWhiteSpace(f.Alias) ? f.Name : f.Alias!;

    /// <summary>云文件 ToolTip：云盘名 + 文件ID/链接（原主文件 BuildCloudToolTip；云标记字形属存量，见 issue 252）。
    /// 主文件里那份副本仍在服务 **Popup 布局**的视图（`BuildFileAreaPopupContent` 未迁），
    /// 待该视图迁移时收掉 —— 届时这里成为唯一实现。</summary>
    public static string CloudToolTip(FileAreaItem fileItem)
    {
        var space = string.IsNullOrEmpty(fileItem.CloudSpaceName)
            ? Framework.Lang.T("cloudDrive.networkFile")
            : fileItem.CloudSpaceName;
        var target = fileItem.CloudFileId ?? fileItem.CloudUrl ?? fileItem.Path;
        return $"☁️ {space}：{target}";
    }

    /// <summary>云文件/云目录图标：基础图标 + 右下角云标记（原主文件 BuildCloudIcon，三档尺寸由调用方给）。
    /// 同 <see cref="CloudToolTip"/>：主文件那份副本仍在服务 Popup 布局的视图，待其迁移时收掉。</summary>
    public static Grid CloudIcon(bool isFolder, double iconSize)
    {
        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        grid.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = isFolder ? "📁" : "📄",
            FontSize = iconSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        grid.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = "☁️",
            FontSize = Math.Max(8, iconSize * 0.45),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        });
        return grid;
    }

    private UIElement BuildIconItem(FileAreaItem fileItem, bool isLarge, bool editMode)
    {
        var iconSize = isLarge ? 48 : 28;
        var isFolder = fileItem.IsFolder;
        var isCloud = fileItem.IsCloudFile;

        // 项宽不写死：撑满单元格（容器宽度 ÷ 列数），名称在单元格内换行并居中
        var iconStack = new StackPanel
        {
            Margin = new Thickness(4),
            Cursor = Cursors.Hand,
            Tag = isFolder ? "__folder__" : null   // 宿主的落点判定按这个标记识别目录项
        };

        var cloudIconGrid = isCloud ? CloudIcon(isFolder, iconSize) : null;
        FrameworkElement iconElement = cloudIconGrid != null
            ? cloudIconGrid
            : new Emoji.Wpf.TextBlock
            {
                Text = isFolder ? "📁" : "📄",
                FontSize = iconSize,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        // 图标套一层图标大小的 Grid：编辑模式的删除按钮才能贴着图标右缘（而非整个单元格）
        var iconHolder = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        iconHolder.Children.Add(iconElement);
        iconStack.Children.Add(iconHolder);

        var nameText = new Emoji.Wpf.TextBlock
        {
            Text = DisplayName(fileItem),
            FontSize = UiTokens.Font(isLarge ? "smallPlus" : "small"),   // 旧实现：大图标写死 12、小图标写死 11
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = isLarge ? 32 : 16,
            ToolTip = isCloud ? CloudToolTip(fileItem) : fileItem.Path,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTokens.SetBrush(nameText, TextBlock.ForegroundProperty, "text.main");
        iconStack.Children.Add(nameText);

        var row = (Element: (Panel)iconStack, Item: fileItem, Name: nameText, IsIconLayout: true,
            DeleteButton: (Button?)null, OpenButton: (Button?)null, CloudIcon: cloudIconGrid);

        // 编辑模式：hover 显示删除（显隐属视觉，删除动作归宿主）
        if (editMode)
        {
            var delBtn = new Button
            {
                Content = "✕",
                FontSize = UiTokens.Font("tiny"),   // 旧实现写死的 9 —— 阶梯无 9 档，取语义最近的 tiny(10)，偏差 1px 有意接受（同 PomodoroTimerNode 的 22→20）
                Width = 16,
                Height = 16,
                Background = Brushes.IndianRed,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Right,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, -iconSize - 4, 0, 0)
            };
            var delIconBorder = new Border
            {
                CornerRadius = Services.ThemeTokens.Radius(8),
                Child = delBtn
            };
            // 删除按钮叠在 iconHolder 上，随图标居中，不受单元格宽度影响
            iconHolder.Children.Add(delIconBorder);
            row.DeleteButton = delBtn;

            iconStack.MouseEnter += (_, _) => delIconBorder.Visibility = Visibility.Visible;
            iconStack.MouseLeave += (_, _) => delIconBorder.Visibility = Visibility.Collapsed;
        }

        _rows.Add(row);
        return iconStack;
    }

    private UIElement BuildListItem(FileAreaItem fileItem, bool editMode)
    {
        var isFolder = fileItem.IsFolder;
        var isCloud = fileItem.IsCloudFile;

        var rowPanel = new DockPanel
        {
            Margin = new Thickness(0, 2, 0, 2),
            Tag = isFolder ? "__folder__" : null
        };

        var delBtn = new Button
        {
            Content = "✕",
            FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
            Padding = new Thickness(3, 0, 3, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed
        };
        UiTokens.SetBrush(delBtn, Control.ForegroundProperty, "text.muted");

        var openBtn = new Button
        {
            Content = "📂",
            FontSize = UiTokens.Font("tiny"),   // 旧实现 FS(10)
            Padding = new Thickness(3, 0, 3, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed
        };

        var nameBlock = new Emoji.Wpf.TextBlock
        {
            Text = DisplayName(fileItem),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = isCloud ? CloudToolTip(fileItem) : fileItem.Path
        };
        UiTokens.SetBrush(nameBlock, TextBlock.ForegroundProperty, "text.main");

        var iconNamePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand
        };
        var cloudIconGrid = isCloud ? CloudIcon(isFolder, 15) : null;
        FrameworkElement iconEl = cloudIconGrid != null
            ? cloudIconGrid
            : new Emoji.Wpf.TextBlock
            {
                Text = isFolder ? "📁" : "📄",
                FontSize = UiTokens.Font("large"),   // 旧实现 FS(15)：token large = 15，值相同
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
        iconNamePanel.Children.Add(iconEl);
        iconNamePanel.Children.Add(nameBlock);

        DockPanel.SetDock(delBtn, Dock.Right);
        DockPanel.SetDock(openBtn, Dock.Right);
        rowPanel.Children.Add(delBtn);
        rowPanel.Children.Add(openBtn);
        rowPanel.Children.Add(iconNamePanel);

        // hover 显示按钮（编辑模式显删除与打开，否则只显打开）—— 仅视觉，动作归宿主。
        // 注意：非编辑模式也构造删除钮（旧实现如此），但它从不显形。
        if (editMode)
        {
            rowPanel.MouseEnter += (_, _) => { delBtn.Visibility = Visibility.Visible; openBtn.Visibility = Visibility.Visible; };
            rowPanel.MouseLeave += (_, _) => { delBtn.Visibility = Visibility.Collapsed; openBtn.Visibility = Visibility.Collapsed; };
        }
        else
        {
            rowPanel.MouseEnter += (_, _) => openBtn.Visibility = Visibility.Visible;
            rowPanel.MouseLeave += (_, _) => openBtn.Visibility = Visibility.Collapsed;
        }

        _rows.Add((Element: (Panel)rowPanel, Item: fileItem, Name: nameBlock, IsIconLayout: false,
            DeleteButton: delBtn, OpenButton: openBtn, CloudIcon: cloudIconGrid));
        return rowPanel;
    }
}
