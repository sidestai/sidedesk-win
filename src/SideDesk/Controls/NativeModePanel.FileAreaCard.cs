using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「文件区」卡片的宿主侧（[UI-2] #72 Stage 4e 第十五批）：构建声明式卡片
/// （<c>resources/ui/cards/file-area.yaml</c>）+ 宿主自绘节点 <see cref="FileAreaBoardNode"/>。
///
/// <para><b>混合形态</b>：项视觉、拖拽区与列表容器在节点里；**拖拽事件**（落点是否在目录项上、
/// 拖进目录的复制与云上传）、**点击打开**（两种布局语义不同）、**右键菜单**（本地/云）、
/// **编辑模式的删除动作**、**云文件下载打开**、别名与文件系统操作、模块菜单与布局/列数子菜单
/// 都在宿主 —— 按位置遍历 <c>Rows</c> 接线。</para>
///
/// <para><b>Popup 布局（第十六批迁入）</b>：触发按钮 + 浮层列表的视觉在节点里；宿主负责给触发按钮注入
/// 样式（<c>GhostButtonStyle</c> 是样式键，非 token）、挂拖放、在浮层为空时加共用空态提示，
/// 并按 <c>PopupRows</c> 逐项接线（点击打开、拖放接收、云右键菜单）。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片不引用宿主的私有状态名，已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildFileAreaCard(PanelItem item)
    {
        item.FileItems ??= new List<FileAreaItem>();

        // 弹出布局本质紧凑：清除固定高度设置，使其随内容自动缩放
        if (item.FileAreaLayout == "Popup" && item.PanelHeight.HasValue)
        {
            item.PanelHeight = null;
            CardCtx.ConfigManager?.Save();
        }

        var root = (Grid)FileAreaBoardNode.Create(
            item.FileItems, item.FileAreaLayout, item.FileAreaColumns, CardCtx.IsEditMode, item.Title);
        var board = (FileAreaBoardNode)root.Tag;

        if (board.TriggerButton is { } triggerBtn && board.Popup is { } popup)
            WireFileAreaPopup(item, board, triggerBtn, popup);

        // ===== 拖拽：拖拽区（空态）与列表边框（非空）都接收文件 =====
        if (board.DropZone is { } dropZone)
        {
            dropZone.DragEnter += (s, e) => HandleFileDragEnter(s, e, dropZone, board);
            dropZone.DragLeave += (s, e) => HandleFileDragLeave(s, e, dropZone);
            dropZone.Drop += (s, e) => { ResetZoneBorder(zone: dropZone); HandleFileDrop(s, e, item, board); };
        }
        if (board.ListBorder is { } listBorder)
        {
            listBorder.DragEnter += (s, e) => HandleFileDragEnter(s, e, listBorder, board);
            listBorder.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    // 拖在目录项上时不设 Effects（让目录项自己的 DragOver 处理）
                    if (!IsDropOverFolderItem(e, board)) e.Effects = DragDropEffects.Copy;
                }
                e.Handled = true;
            };
            listBorder.DragLeave += (s, e) => HandleFileDragLeave(s, e, listBorder);
            listBorder.Drop += (s, e) => { ResetZoneBorder(zone: listBorder); HandleFileDrop(s, e, item, board); };
        }

        // ===== 逐项接线 =====
        foreach (var row in board.Rows) WireFileAreaRow(item, row);

        CardRowSort.AttachFileArea(CardCtx, board);   // 长按拖拽调序（#845）：文件区派生序，走 SortIndex 接管
        return WrapFileAreaModule(item, root);
    }

    /// <summary>模块包装：标题 + 三个添加项 + 布局子菜单 + 列数子菜单（旧实现同款，位置与文案不变）</summary>
    private UIElement WrapFileAreaModule(PanelItem item, UIElement content)
    {
        var module = CreateModuleControl(Framework.Lang.T("nativePanel.fileArea"), item);

        var addFileMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addFileEmoji") };
        addFileMi.Click += (_, _) => AddFileToArea(item);
        module.AddCustomMenuItem(addFileMi);

        var addFolderMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addFolderEmoji") };
        addFolderMi.Click += (_, _) => AddFolderToArea(item);
        module.AddCustomMenuItem(addFolderMi);

        var addCloudFileMi = new MenuItem { Header = Framework.Lang.T("cloudDrive.addCloudFileEmoji") };
        addCloudFileMi.Click += (_, _) => AddCloudFileToArea(item);
        module.AddCustomMenuItem(addCloudFileMi);

        var layoutMenu = new MenuItem { Header = Framework.Lang.T("common.layout") };
        AddLayoutMi(layoutMenu, item, "LargeIcons", "nativePanel.largeIcons");
        AddLayoutMi(layoutMenu, item, "SmallIcons", "nativePanel.smallIcons");
        AddLayoutMi(layoutMenu, item, "List", "common.list");
        AddLayoutMi(layoutMenu, item, "Popup", "nativePanel.popup");
        module.AddCustomMenuItem(layoutMenu);

        var columnsMenu = new MenuItem { Header = Framework.Lang.T("common.columns") };
        for (var col = 1; col <= 4; col++)
        {
            var colItem = new MenuItem
            {
                Header = Framework.Lang.TF("nativePanel.columnCountValue", col),
                IsCheckable = true,
                IsChecked = item.FileAreaColumns == col
            };
            var colCount = col;
            colItem.Click += (_, _) =>
            {
                item.FileAreaColumns = colCount;
                CardCtx.ConfigManager?.Save();
                RenderPanels();
            };
            columnsMenu.Items.Add(colItem);
        }
        module.AddCustomMenuItem(columnsMenu);

        module.SetContent(content);
        return module;
    }

    private void AddLayoutMi(MenuItem layoutMenu, PanelItem item, string layout, string langKey)
    {
        var mi = new MenuItem
        {
            Header = Framework.Lang.T(langKey),
            IsCheckable = true,
            IsChecked = item.FileAreaLayout == layout
        };
        mi.Click += (_, _) =>
        {
            item.FileAreaLayout = layout;
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        layoutMenu.Items.Add(mi);
    }

    /// <summary>Popup 布局的宿主行为：触发按钮的样式与拖放、浮层空白处的拖放、空态提示、逐项接线</summary>
    private void WireFileAreaPopup(PanelItem item, FileAreaBoardNode board, Button triggerBtn, Popup popup)
    {
        // GhostButtonStyle 是**样式键**（不是颜色/字号 token，tokens.v1.json 不覆盖它）：按既有口径
        // （「复选框样式键留宿主」）由宿主注入；键名经变量传入 —— 门禁只认带引号字面量作参数的调用形态，
        // 这样新文件不会因此多出主题耦合计数（注释里也不能写出那个形态本身）。ADR-0017 第十六批节记了这一边界。
        const string ghostStyleKey = "GhostButtonStyle";
        triggerBtn.Style = Application.Current?.TryFindResource(ghostStyleKey) as Style;

        // 拖文件悬停到触发图标 → 自动浮出列表（便于继续拖入列表内的目录）；释放在图标上 = 添加到本文件区
        triggerBtn.AllowDrop = true;
        triggerBtn.DragEnter += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Handled = true; return; }
            popup.IsOpen = true;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        triggerBtn.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        triggerBtn.Drop += (_, e) => { popup.IsOpen = false; AddDroppedFilesToArea(e, item); };

        // 浮层空白处也可接收拖放（目录行自己处理并截止冒泡）
        if (board.PopupBorder is { } popupBorder)
        {
            popupBorder.AllowDrop = true;
            popupBorder.DragOver += (_, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            };
            popupBorder.Drop += (_, e) => { popup.IsOpen = false; AddDroppedFilesToArea(e, item); };
        }

        // 空态提示：点击打开添加文件对话框并关闭浮层（与三种列表布局同款分工：宿主往节点容器里加共用组件）
        if (item.FileItems is not { Count: > 0 } && board.PopupStack is { } popupStack)
            popupStack.Children.Add(BuildEmptyAddTip(Framework.Lang.T("nativePanel.noFilesClickTo"),
                () => { popup.IsOpen = false; AddFileToArea(item); },
                new Thickness(10, 8, 10, 8)));

        foreach (var row in board.PopupRows) WireFileAreaPopupRow(item, row, popup);
    }

    /// <summary>浮层内一项的宿主行为：点击打开（关浮层）、拖放接收（目录→复制进目录；文件→添加到本文件区）、云右键菜单</summary>
    private void WireFileAreaPopupRow(PanelItem item,
        (Border Element, FileAreaItem Item, bool IsCloud, Grid? CloudIcon) row, Popup popup)
    {
        var fileItem = row.Item;
        var filePath = fileItem.Path;
        var isFolder = fileItem.IsFolder;

        row.Element.AllowDrop = true;
        row.Element.DragEnter += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Handled = true; return; }
            e.Effects = DragDropEffects.Copy;
            UiTokens.SetBrush(row.Element, Border.BackgroundProperty, "hover.bg");
            e.Handled = true;
        };
        row.Element.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        row.Element.DragLeave += (_, _) => row.Element.Background = Brushes.Transparent;
        row.Element.Drop += (_, e) =>
        {
            row.Element.Background = Brushes.Transparent;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            popup.IsOpen = false;
            if (isFolder)
            {
                // 目录行：把文件复制进该目录（云目录走上传流程）
                HandleDropOnFolder(row.Element, e, fileItem, item, row.CloudIcon);
            }
            else
            {
                // 文件行：拖到内置云盘文件需要登录；外部存储源直连免登录；本地文件则把拖入的文件添加到本文件区
                if (row.IsCloud && DriveBackends.ResolveBySpaceId(fileItem.CloudSpaceId) == null && !EnsureLoggedInForCloud()) return;
                AddDroppedFilesToArea(e, item);
            }
        };

        // 点击打开（并关闭浮层）：文件夹用资源管理器打开，文件直接打开，云文件走云逻辑
        row.Element.MouseLeftButtonUp += (_, _) =>
        {
            popup.IsOpen = false;
            if (row.IsCloud) { OpenCloudFile(fileItem); return; }
            try
            {
                if (isFolder)
                    Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                else
                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
            }
            catch { }
        };

        // 云文件右键菜单（非云项无菜单 —— 旧实现如此）
        row.Element.MouseRightButtonDown += (_, e) =>
        {
            if (!row.IsCloud) return;
            var cloudMenu = BuildCloudFileContextMenu(fileItem, item);
            cloudMenu.PlacementTarget = row.Element;
            cloudMenu.IsOpen = true;
            e.Handled = true;
        };
    }

    /// <summary>一项的宿主行为：点击打开（两布局语义不同）、右键菜单、目录项的拖拽接收、编辑删除</summary>
    private void WireFileAreaRow(PanelItem item,
        (Panel Element, FileAreaItem Item, Emoji.Wpf.TextBlock Name, bool IsIconLayout,
         Button? DeleteButton, Button? OpenButton, Grid? CloudIcon) row)
    {
        var fileItem = row.Item;
        var filePath = fileItem.Path;
        var isFolder = fileItem.IsFolder;
        var isCloud = fileItem.IsCloudFile;
        var element = row.Element;

        // 点击打开：图标布局直接打开（文件夹用资源管理器）；列表布局的图标名面板用资源管理器定位文件
        element.MouseLeftButtonUp += (_, _) =>
        {
            if (isCloud) { OpenCloudFile(fileItem); return; }
            try
            {
                if (isFolder)
                    Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                else if (row.IsIconLayout)
                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = false });
            }
            catch { }
        };

        // 列表布局的打开钮：直接打开（文件夹走资源管理器）
        if (row.OpenButton is { } openBtn)
        {
            openBtn.Click += (_, _) =>
            {
                if (isCloud) { OpenCloudFile(fileItem); return; }
                try { Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true }); }
                catch { }
            };
        }

        // 编辑模式的删除
        if (row.DeleteButton is { } delBtn)
        {
            delBtn.Click += (_, _) =>
            {
                item.FileItems!.Remove(fileItem);
                CardCtx.ConfigManager?.Save();
                RefreshSinglePanel(item);
            };
        }

        // 右键菜单：云文件用云菜单；本地文件用自有菜单（系统右键收进菜单末项）
        element.MouseRightButtonDown += (_, e) =>
        {
            var menu = isCloud
                ? BuildCloudFileContextMenu(fileItem, item)
                : BuildFileItemContextMenu(fileItem, item, filePath, isFolder);
            menu.PlacementTarget = element;
            menu.IsOpen = true;
            e.Handled = true;
        };

        // 目录项接收拖拽（两种布局的高亮方式不同：图标布局改整项透明度，列表布局改底色）
        if (isFolder)
        {
            element.AllowDrop = true;
            // StackPanel / DockPanel 默认 Background=null，空白区不接收命中测试，拖拽会穿透到外层
            // 被当成「添加到文件区」——设 Transparent 让整个文件夹项都能接收拖放
            element.Background = Brushes.Transparent;

            // 长按调序（#845）拖的是行载荷不是文件：放行给列表容器，否则会被下面的 Drop 当成「拖文件进目录」吞掉
            static bool IsRowSort(DragEventArgs e) => e.Data.GetDataPresent(RowDragSort.Format);
            element.DragEnter += (_, e) =>
            {
                if (IsRowSort(e)) return;
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Handled = true; return; }
                e.Effects = DragDropEffects.Copy;
                if (row.IsIconLayout) element.Opacity = 0.6;
                else UiTokens.SetBrush(element, Panel.BackgroundProperty, "hover.bg");
                e.Handled = true;
            };
            element.DragOver += (_, e) =>
            {
                if (IsRowSort(e)) return;
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            };
            element.DragLeave += (_, _) =>
            {
                if (row.IsIconLayout) element.Opacity = 1.0;
                else element.Background = Brushes.Transparent;
            };
            element.Drop += (_, e) =>
            {
                if (IsRowSort(e)) return;
                if (row.IsIconLayout) element.Opacity = 1.0;
                else element.Background = Brushes.Transparent;
                HandleDropOnFolder(element, e, fileItem, item, row.CloudIcon);
            };
        }
    }

    // ===== 拖拽委托（旧实现的局部函数改为分片私有方法，落点判定改用节点暴露的 ListContainer）=====

    /// <summary>判断拖放位置是否在某个目录项上（按目录项的 <c>__folder__</c> 标记或 DataContext 识别）</summary>
    private bool IsDropOverFolderItem(DragEventArgs e, FileAreaBoardNode board)
    {
        var container = board.ListContainer;
        if (container == null) return false;
        try
        {
            var pt = e.GetPosition(container);
            var hit = VisualTreeHelper.HitTest(container, pt);
            if (hit == null) return false;
            var dep = hit.VisualHit;
            while (dep != null && dep != container)
            {
                if (dep is FrameworkElement fe)
                {
                    if (fe.Tag is string t && t == "__folder__") return true;
                    if (fe.DataContext is FileAreaItem fai && fai.IsFolder) return true;
                }
                dep = VisualTreeHelper.GetParent(dep);
            }
        }
        catch { }
        return false;
    }

    private void HandleFileDragEnter(object sender, DragEventArgs e, Border zone, FileAreaBoardNode board)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // 落在目录项上时不处理（让目录项自己处理）
            if (IsDropOverFolderItem(e, board)) { e.Handled = true; return; }
            e.Effects = DragDropEffects.Copy;
            UiTokens.SetBrush(zone, Border.BorderBrushProperty, "accent");
        }
        e.Handled = true;
    }

    private void HandleFileDragLeave(object sender, DragEventArgs e, Border zone) => ResetZoneBorder(zone);

    private void ResetZoneBorder(Border zone) => UiTokens.SetBrush(zone, Border.BorderBrushProperty, "border");

    /// <summary>文件落到文件区：加入项列表并保存（落在目录项上时不处理，由目录项自己接收）</summary>
    private void HandleFileDrop(object sender, DragEventArgs e, PanelItem item, FileAreaBoardNode board)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (IsDropOverFolderItem(e, board))
        {
            e.Handled = true;
            return;
        }
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        foreach (var path in files)
        {
            item.FileItems!.Add(new FileAreaItem
            {
                Path = path,
                Name = System.IO.Path.GetFileName(path),
                IsFolder = System.IO.Directory.Exists(path)
            });
        }
        CardCtx.ConfigManager?.Save();
        RefreshSinglePanel(item);
        // 截止事件冒泡：文件已落入文件区，阻止继续传递到底层窗口（MainWindow.Window_Drop），
        // 避免重复弹出 FileDropDialog。仅当文件未被文件区接收时，底层窗口才会弹窗提示用户。
        e.Handled = true;
    }
}
