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
/// <para><b>`Popup` 布局</b>（第十六批迁入）：触发按钮（竖排大图标 + 「标题（项数）」）+ 浮层列表
/// （圆角边框 + 滚动 + 每项一行）。浮层的开关与 <c>StaysOpen=false</c> 的级联在节点里；拖放、
/// 点击打开与云右键菜单归宿主，按 <see cref="PopupRows"/> 接线。</para>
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

    // ===== Popup 布局（桌面快捷方式风格：触发按钮 + 浮层列表）=====
    private Button? _triggerButton;
    private Popup? _popup;
    private Border? _popupBorder;
    private StackPanel? _popupStack;
    private readonly List<(Border Element, FileAreaItem Item, bool IsCloud, Grid? CloudIcon)> _popupRows = new();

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

    /// <summary>Popup 布局的触发按钮（宿主设样式与挂拖拽；点击开关浮层在节点内）</summary>
    public Button? TriggerButton => _triggerButton;

    /// <summary>Popup 布局的浮层（宿主在项被点击/拖放后关闭它）</summary>
    public Popup? Popup => _popup;

    /// <summary>Popup 布局的浮层边框（宿主挂拖放：释放在空白处 = 添加到本文件区）</summary>
    public Border? PopupBorder => _popupBorder;

    /// <summary>Popup 布局的项容器（宿主在列表为空时往里加空态提示 —— 与三种列表布局同款分工）</summary>
    public StackPanel? PopupStack => _popupStack;

    /// <summary>Popup 布局的行原语（宿主挂点击打开、拖放接收与云右键菜单）</summary>
    public IReadOnlyList<(Border Element, FileAreaItem Item, bool IsCloud, Grid? CloudIcon)> PopupRows => _popupRows;

    /// <summary>工厂：按项列表与布局建视觉。<paramref name="layout"/> 为 List / LargeIcons / SmallIcons / Popup。
    /// Popup 布局返回包裹触发按钮的容器（浮层经 <see cref="Popup"/> 暴露、项在 <see cref="PopupRows"/> 里），
    /// 其余三种返回列表容器。<paramref name="title"/> 是卡片标题（经 <c>fileArea.title</c> 传入），仅 Popup 的 label 用。</summary>
    public static UIElement Create(IReadOnlyList<FileAreaItem> items, string layout, int columns, bool editMode,
        string? title = null)
    {
        if (layout == "Popup") return BuildPopup(items, title);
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
    /// Popup 布局迁入后主文件那份副本已删除，这里是唯一实现。</summary>
    public static string CloudToolTip(FileAreaItem fileItem)
    {
        var space = string.IsNullOrEmpty(fileItem.CloudSpaceName)
            ? Framework.Lang.T("cloudDrive.networkFile")
            : fileItem.CloudSpaceName;
        var target = fileItem.CloudFileId ?? fileItem.CloudUrl ?? fileItem.Path;
        return $"☁️ {space}：{target}";
    }

    /// <summary>云文件/云目录图标：基础图标 + 右下角云标记（原主文件 BuildCloudIcon，三档尺寸由调用方给）。
    /// 同 <see cref="CloudToolTip"/>：主文件那份副本已随 Popup 布局迁入而删除。</summary>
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
            // 删除按钮叠在 iconHolder 上随图标居中；Border 恒可见只作圆角裁剪，切的是按钮自身（修 issue 253）
            iconHolder.Children.Add(delIconBorder);
            row.DeleteButton = delBtn;

            iconStack.MouseEnter += (_, _) => delBtn.Visibility = Visibility.Visible;
            iconStack.MouseLeave += (_, _) => delBtn.Visibility = Visibility.Collapsed;
        }

        _rows.Add(row);
        return iconStack;
    }

    /// <summary>去掉标题开头的 emoji/符号（如「📁 文件区」→「文件区」）—— 原主文件 StripLeadingEmoji，
    /// Popup 的 label 用它避免与文件夹图标重复。</summary>
    public static string StripLeadingEmoji(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsSurrogate(c)) { i += 2; continue; }                    // emoji 代理对
            if (c == '\uFE0F' || char.IsWhiteSpace(c)) { i++; continue; }     // 变体选择符 / 空白
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(s, i);
            if (cat == System.Globalization.UnicodeCategory.OtherSymbol) { i++; continue; }
            break;
        }
        return s.Substring(i).Trim();
    }

    /// <summary>Popup 布局：桌面快捷方式风格 —— 竖排大图标 + 「标题（项数）」的触发按钮 + 浮层列表。
    /// 浮层的开关与级联在节点里；拖放、点击打开、右键菜单归宿主（按 <see cref="PopupRows"/> 接线）。
    /// 返回 Grid 包裹的触发按钮，与三种列表布局的「容器」返回形态一致（Tag 同样回挂节点）。</summary>
    private static UIElement BuildPopup(IReadOnlyList<FileAreaItem> items, string? title)
    {
        var node = new FileAreaBoardNode();

        // label：取卡片标题（去掉开头 emoji 避免与文件夹图标重复）并附加项数
        var label = string.IsNullOrEmpty(title) ? Framework.Lang.T("common.fileArea") : title!;
        label = StripLeadingEmoji(label);
        if (label.Length == 0) label = Framework.Lang.T("common.fileArea");
        label = $"{label}（{items.Count}）";

        var triggerContent = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        triggerContent.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = "📁",
            FontSize = UiTokens.Font("hero"),   // 旧实现 FS(30)：阶梯无 30 档，取语义最近的 hero(32)，偏差 2px 有意接受（同 PomodoroTimerNode 的 22→20）
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var labelText = new Emoji.Wpf.TextBlock
        {
            Text = label,
            FontSize = UiTokens.Font("small"),   // 旧实现写死的 11
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0),
            MaxWidth = 120,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UiTokens.SetBrush(labelText, TextBlock.ForegroundProperty, "text.main");
        triggerContent.Children.Add(labelText);

        var triggerBtn = new Button
        {
            Content = triggerContent,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(2),
            Padding = new Thickness(10, 4, 10, 4)
        };

        var popup = new Popup
        {
            PlacementTarget = triggerBtn,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true
        };

        var popupStack = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var fileItem in items.OrderByDescending(f => f.AddedAt))
        {
            var item = BuildPopupItem(fileItem);
            popupStack.Children.Add(item.Element);
            node._popupRows.Add(item);
        }

        var popupScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 360,
            Content = popupStack
        };

        var popupBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = Services.ThemeTokens.Radius(6),
            Padding = new Thickness(4),
            MinWidth = 190,
            Child = popupScroll
        };
        UiTokens.SetBrush(popupBorder, Border.BackgroundProperty, "bg.panel");
        UiTokens.SetBrush(popupBorder, Border.BorderBrushProperty, "border");
        popup.Child = popupBorder;

        // 点击开关浮层（级联与失焦关闭由 WPF 的 StaysOpen=false 负责）
        triggerBtn.Click += (_, _) => popup.IsOpen = !popup.IsOpen;

        node._triggerButton = triggerBtn;
        node._popup = popup;
        node._popupBorder = popupBorder;
        node._popupStack = popupStack;

        var host = new Grid();
        host.Children.Add(triggerBtn);
        host.Tag = node;   // 与三种列表布局一致：宿主从返回的容器取回节点
        return host;
    }

    /// <summary>浮层内的一项：圆角行 + 图标 + 名称（点击打开、拖放与云右键菜单归宿主）</summary>
    private static (Border Element, FileAreaItem Item, bool IsCloud, Grid? CloudIcon) BuildPopupItem(FileAreaItem fileItem)
    {
        var isFolder = fileItem.IsFolder;
        var isCloud = fileItem.IsCloudFile;

        var row = new Border
        {
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = Services.ThemeTokens.Radius(4),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand
        };
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        var cloudIconGrid = isCloud ? CloudIcon(isFolder, 15) : null;
        FrameworkElement iconEl = cloudIconGrid != null
            ? cloudIconGrid
            : new Emoji.Wpf.TextBlock
            {
                Text = isFolder ? "📁" : "📄",
                FontSize = UiTokens.Font("large"),   // 旧实现 FS(15)：token large = 15，值相同
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
        sp.Children.Add(iconEl);
        var nameText = new Emoji.Wpf.TextBlock
        {
            Text = fileItem.Name,
            FontSize = UiTokens.Font("smallPlus"),   // 旧实现写死的 12
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = isCloud ? CloudToolTip(fileItem) : fileItem.Path
        };
        UiTokens.SetBrush(nameText, TextBlock.ForegroundProperty, "text.main");
        sp.Children.Add(nameText);
        row.Child = sp;

        // 悬停高亮（纯视觉；拖放时宿主复用同一语义色）
        row.MouseEnter += (_, _) => UiTokens.SetBrush(row, Border.BackgroundProperty, "hover.bg");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;

        return (row, fileItem, isCloud, cloudIconGrid);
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
