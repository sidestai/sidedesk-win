using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.Services;

namespace SideDesk.Views;

/// <summary>
/// 分组面板构建器（#331：从 QuickGroupUIService.PanelBuilding 迁出）。
/// 构建分组卡片（标题栏/内容区/弹出菜单触发按钮），交互经 <see cref="IQuickGroupWidgetHost"/> 回调。
/// </summary>
internal sealed class QuickGroupPanelBuilder(IQuickGroupWidgetHost host, QuickGroupWidgetBuilder widgetBuilder)
{
    /// <summary>创建组间拖拽排序指示条（#331：控件构造留在 Views/）</summary>
    internal static Border CreateDragIndicator() => new Border
    {
        Height = 3,
        Background = Brushes.DodgerBlue,
        Margin = new Thickness(0, 2, 0, 2),
        Visibility = Visibility.Collapsed,
        Tag = "__indicator__"
    };
    /// <summary>构建分组卡片</summary>
    internal Border BuildGroupPanel(QuickGroup group)
    {
        void ToggleHideFrame()
        {
            group.HideFrame = !group.HideFrame;
            Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(group);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            if (!string.IsNullOrEmpty(host.BoundGroupId)) host.LoadSingleGroup(host.BoundGroupId);
            else host.LoadGroups();
        }

        var border = new Border
        {
            CornerRadius = new CornerRadius(group.HideFrame ? 0 : 4),
            Margin = new Thickness(0, 0, 0, group.HideFrame ? 8 : 5),
            Padding = new Thickness(group.HideFrame ? 0 : 2),
            Tag = group.Id
        };
        QuickGroupWidgetBuilder.ApplyModuleBackground(border);

        var outerPanel = new StackPanel();

        // 标题栏
        var titleBar = new DockPanel { Margin = new Thickness(5, 3, 5, 3) };
        bool panelBound = !string.IsNullOrEmpty(host.BoundGroupId);
        titleBar.Tag = panelBound ? Controls.ModuleControl.DragHandleTag : group.Id;
        if (panelBound && host.IsEditMode)
            titleBar.Cursor = Cursors.SizeAll;
        if (group.HideFrame)
            titleBar.Visibility = Visibility.Collapsed;

        // 组间拖拽排序（仅旧版多分组容器模式）
        if (!panelBound)
        {
            Point dragStartPoint = default;
            bool dragReady = false;
            titleBar.MouseLeftButtonDown += (s, ev) => { dragStartPoint = ev.GetPosition(titleBar); dragReady = true; };
            titleBar.MouseMove += (s, ev) =>
            {
                if (dragReady && ev.LeftButton == MouseButtonState.Pressed)
                {
                    Point pos = ev.GetPosition(titleBar);
                    if (Math.Abs(pos.X - dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                        Math.Abs(pos.Y - dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
                    {
                        dragReady = false;
                        var data = new DataObject("QuickGroupId", group.Id);
                        DragDrop.DoDragDrop(border, data, DragDropEffects.Move);
                    }
                }
            };
            titleBar.MouseLeftButtonUp += (s, ev) => { dragReady = false; };
        }

        // 右键菜单
        titleBar.MouseRightButtonUp += (s, ev) =>
        {
            var rmenu = new ContextMenu();
            var editGrpItem = new MenuItem { Header = Framework.Lang.T("nativePanel.editShortcutGroup") };
            editGrpItem.Click += (s2, ev2) => host.ShowEditGroupDialog(group);
            rmenu.Items.Add(editGrpItem);
            var delItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteShortcutGroup") };
            delItem.Click += (s2, ev2) =>
            {
                bool hasModules = group.ChildPanels != null && group.ChildPanels.Count > 0;
                string message = hasModules
                    ? Framework.Lang.TF("nativePanel.deleteGroupWithModulesConfirm", group.Name, group.ChildPanels!.Count)
                    : Framework.Lang.TF("nativePanel.deleteGroupConfirmStraight", group.Name);
                if (ThemedMessageBox.Confirm(host.OwnerWindow, message, Framework.Lang.T("common.confirm")))
                {
                    Composition.AppContainer.Resolve<QuickGroupService>().RemoveGroup(group.Id);
                    Composition.AppContainer.Resolve<QuickGroupService>().Save();
                    (border.Parent as Panel)?.Children.Remove(border);
                    host.NotifyGroupDeleted(group.Id);
                }
            };
            rmenu.Items.Add(delItem);
            var hideItem = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = group.HideFrame };
            hideItem.Click += (s2, ev2) => ToggleHideFrame();
            rmenu.Items.Add(hideItem);
            rmenu.PlacementTarget = titleBar;
            rmenu.Placement = PlacementMode.MousePoint;
            rmenu.IsOpen = true;
            ev.Handled = true;
        };

        // ▼ 菜单按钮
        var toggleBtn = new Button
        {
            Content = "▼", Width = 22, Height = 22,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), FontSize = UiTokens.Font("tiny", 10), Padding = new Thickness(0)
        };
        // #694 同族：BorderThickness=0 的按钮走默认模板时，主题部件退化环境（Wine 兜底矩形/高对比）会画出边框——
        // 挂自绘 IconButton 模板（零主题部件），行为可预期（同 ModuleControl._menuBtn / 分组 arrowBtn 的修法）
        toggleBtn.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        UiTokens.SetBrush(toggleBtn, Button.ForegroundProperty, "text.muted");
        DockPanel.SetDock(toggleBtn, Dock.Right);
        titleBar.Children.Add(toggleBtn);

        // 分组名（#853：字重/字号对齐 ModuleControl 卡片标题——Normal 字重、FS(13) 随「卡片内字体大小」缩放）
        var titleText = new Emoji.Wpf.TextBlock
        {
            Text = $"{group.Name} ({group.Items.Count})",
            FontSize = Framework.AppSettings.Instance.FS(13), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 0, 0), Cursor = Cursors.Hand
        };
        UiTokens.SetBrush(titleText, TextBlock.ForegroundProperty, "text.main");
        titleBar.Children.Add(titleText);
        outerPanel.Children.Add(titleBar);

        bool isList = group.DisplayMode == "list";
        bool isPopup = group.DisplayMode == "popup";

        var contentPanel = new UniformGrid
        {
            Columns = isList ? 1 : group.Columns,
            Tag = "content:" + group.Id,
            AllowDrop = true,
            VerticalAlignment = VerticalAlignment.Top
        };

        // 长按拖拽调序（#840）：容器级挂载，落点按行/格中线算插入位——修掉旧实现「拖到哪都追加末尾」。
        // 弹出菜单模式的项不在 contentPanel 里，另在 BuildPopupTriggerButton 给弹层挂一份；这里仍要挂，
        // 否则「从别的组拖进一个弹出模式的组」会没有落点（旧实现是靠 contentPanel.Drop 兜的）。
        // 竖向/网格判据取活值：分组菜单改列数只改 contentPanel.Columns，不重建面板。
        AttachItemDragSort(contentPanel, group, () => isList || contentPanel.Columns <= 1);

        UIElement contentHost = contentPanel;

        titleText.MouseLeftButtonDown += (s, ev) =>
        {
            group.IsExpanded = !group.IsExpanded;
            contentHost.Visibility = group.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
            Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(group);
        };

        if (isPopup)
        {
            outerPanel.Children.Add(BuildPopupTriggerButton(group));
        }
        else
        {
            foreach (var item in group.Items)
                contentPanel.Children.Add(widgetBuilder.BuildItemButton(item, group.Id, listMode: isList, largeIcon: !isList));
        }

        if (group.ChildPanels != null && group.ChildPanels.Count > 0)
        {
            foreach (var childPanel in group.ChildPanels)
            {
                var widget = widgetBuilder.BuildModuleWidget(childPanel, group.Id);
                if (widget != null) contentPanel.Children.Add(widget);
            }
        }

        if (host.ContentResizer != null) contentHost = host.ContentResizer(contentPanel);
        if (!group.IsExpanded) contentHost.Visibility = Visibility.Collapsed;
        outerPanel.Children.Add(contentHost);
        border.Child = outerPanel;

        // 隐藏外框后标题栏不可见，挂到 border 上保证右键仍可恢复
        if (group.HideFrame)
        {
            var bareMenu = new ContextMenu();
            var bareHide = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = true };
            bareHide.Click += (s, ev) => ToggleHideFrame();
            bareMenu.Items.Add(bareHide);
            border.ContextMenu = bareMenu;
        }

        // ▼ 菜单
        toggleBtn.Click += (s, ev) =>
        {
            var popup = new ContextMenu();

            var addSubMenu = new MenuItem { Header = Framework.Lang.T("common.add") };
            var miProg = new MenuItem { Header = Framework.Lang.T("settings.addProgram") };
            miProg.Click += (s2, ev2) => host.ShowAddItemDialog(group.Id, contentPanel, "program");
            addSubMenu.Items.Add(miProg);
            var miUrl = new MenuItem { Header = Framework.Lang.T("settings.addUrl") };
            miUrl.Click += (s2, ev2) => host.ShowAddItemDialog(group.Id, contentPanel, "url");
            addSubMenu.Items.Add(miUrl);
            var miWin = new MenuItem { Header = Framework.Lang.T("window.addWindow") };
            miWin.Click += (s2, ev2) => host.ShowPickWindowDialog(group.Id);
            addSubMenu.Items.Add(miWin);
            popup.Items.Add(addSubMenu);
            popup.Items.Add(new Separator());

            var expandItem = new MenuItem { Header = group.IsExpanded ? Framework.Lang.T("common.collapse") : Framework.Lang.T("common.expand") };
            expandItem.Click += (s2, ev2) =>
            {
                group.IsExpanded = !group.IsExpanded;
                contentHost.Visibility = group.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
                Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(group);
            };
            popup.Items.Add(expandItem);
            popup.Items.Add(new Separator());

            var editGrpMenuItem = new MenuItem { Header = Framework.Lang.T("nativePanel.editShortcutGroup") };
            editGrpMenuItem.Click += (s2, ev2) => host.ShowEditGroupDialog(group);
            popup.Items.Add(editGrpMenuItem);

            var colItem = new MenuItem { Header = Framework.Lang.T("nativePanel.changeColumnCount") };
            for (int c = 1; c <= 4; c++)
            {
                int col = c;
                var mi = new MenuItem { Header = Framework.Lang.TF("nativePanel.columnCountValue", col), IsChecked = (group.Columns == col) };
                mi.Click += (s2, ev2) => { group.Columns = col; if (group.DisplayMode != "list") contentPanel.Columns = col; Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(group); Composition.AppContainer.Resolve<QuickGroupService>().Save(); };
                colItem.Items.Add(mi);
            }
            popup.Items.Add(colItem);

            var displayItem = new MenuItem { Header = Framework.Lang.T("common.show") };
            var modeGrid = new MenuItem { Header = Framework.Lang.T("nativePanel.largeIcons"), IsCheckable = true, IsChecked = group.DisplayMode == "grid" };
            modeGrid.Click += (s2, ev2) => host.SetDisplayMode(group, "grid");
            displayItem.Items.Add(modeGrid);
            var modeList = new MenuItem { Header = Framework.Lang.T("common.list"), IsCheckable = true, IsChecked = group.DisplayMode == "list" };
            modeList.Click += (s2, ev2) => host.SetDisplayMode(group, "list");
            displayItem.Items.Add(modeList);
            var modePopup = new MenuItem { Header = Framework.Lang.T("common.popupMenu"), IsCheckable = true, IsChecked = group.DisplayMode == "popup" };
            modePopup.Click += (s2, ev2) => host.SetDisplayMode(group, "popup");
            displayItem.Items.Add(modePopup);
            popup.Items.Add(displayItem);
            popup.Items.Add(new Separator());

            var tileItem = new MenuItem { Header = Framework.Lang.T("nativePanel.tileWindows") };
            tileItem.Click += (s2, ev2) => host.TileGroupWindows(group);
            popup.Items.Add(tileItem);
            popup.Items.Add(new Separator());

            var hideFrameItem = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = group.HideFrame };
            hideFrameItem.Click += (s2, ev2) => ToggleHideFrame();
            popup.Items.Add(hideFrameItem);
            popup.Items.Add(new Separator());

            bool canShareGroup = !string.IsNullOrEmpty(group.Panel.ServerId)
                && !string.IsNullOrEmpty(host.OwnerWindowConfig?.ServerId)
                && !string.IsNullOrEmpty(((App)Application.Current).AppSettings.AccountToken)
                && (group.Panel.ShareMode != "reference" || group.Panel.AllowReShare);
            if (canShareGroup)
            {
                var shareGroupItem = new MenuItem { Header = Framework.Lang.T("nativePanel.shareModule") };
                shareGroupItem.Click += (s2, ev2) => host.ShareGroup(group);
                popup.Items.Add(shareGroupItem);
                popup.Items.Add(new Separator());
            }

            var deleteItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteShortcutGroup") };
            deleteItem.Click += (s2, ev2) =>
            {
                bool hasModules = group.ChildPanels != null && group.ChildPanels.Count > 0;
                string message = hasModules
                    ? Framework.Lang.TF("nativePanel.deleteGroupWithModulesConfirm", group.Name, group.ChildPanels!.Count)
                    : Framework.Lang.TF("nativePanel.deleteGroupConfirmStraight", group.Name);
                if (ThemedMessageBox.Confirm(host.OwnerWindow, message, Framework.Lang.T("common.confirm")))
                {
                    Composition.AppContainer.Resolve<QuickGroupService>().RemoveGroup(group.Id);
                    Composition.AppContainer.Resolve<QuickGroupService>().Save();
                    (border.Parent as Panel)?.Children.Remove(border);
                    host.NotifyGroupDeleted(group.Id);
                }
            };
            popup.Items.Add(deleteItem);

            popup.PlacementTarget = toggleBtn;
            popup.Placement = PlacementMode.Bottom;
            popup.IsOpen = true;
        };

        return border;
    }

    /// <summary>快捷项行拖拽载荷：项 + 它当时所属的分组（跨组移动时要知道从哪儿摘）。</summary>
    private sealed record ItemDrag(QuickItem Item, string GroupId);

    /// <summary>
    /// 给快捷项容器挂「长按拖拽调序」（#840/#845）。行 = 容器里 Tag 命中本组某个项 Id 的子元素，
    /// 顺序按 <see cref="QuickGroup.Items"/>（组内子卡片模块的 Tag 不是项 Id，天然被排除在外）。
    /// 同族标识让项可以跨组拖；落到哪一组、组内第几位全由落点算 —— 修掉旧实现「拖到哪都追加末尾」。
    /// </summary>
    private void AttachItemDragSort(Panel container, QuickGroup group, Func<bool> vertical)
    {
        Controls.RowDragSort.Attach(container, new Controls.RowDragSort.Options
        {
            Family = "quickItem",
            VerticalFlow = vertical,
            Rows = () => ItemRows(container, group),
            Commit = drop => CommitItemDrop(group, drop)
        });
    }

    /// <summary>按数据顺序投影出「行元素 + 载荷」：没渲染出元素的项（弹出模式的项不在网格里）自然缺席。</summary>
    private static IReadOnlyList<Controls.RowDragSort.Row> ItemRows(Panel container, QuickGroup group)
    {
        var byTag = new Dictionary<string, FrameworkElement>(container.Children.Count);
        foreach (var child in container.Children)
            if (child is FrameworkElement fe && fe.Tag is string tag) byTag[tag] = fe;
        var rows = new List<Controls.RowDragSort.Row>(group.Items.Count);
        foreach (var item in group.Items)
            if (byTag.TryGetValue(item.Id, out var fe)) rows.Add(new Controls.RowDragSort.Row(fe, new ItemDrag(item, group.Id)));
        return rows;
    }

    /// <summary>落点提交：同组按落点插入，跨组从源组摘除后按落点插入目标组；两边都重排序号再落盘重建。</summary>
    private void CommitItemDrop(QuickGroup target, Controls.RowDragSort.Drop drop)
    {
        if (drop.Payload.Data is not ItemDrag drag) return;
        var svc = Composition.AppContainer.Resolve<QuickGroupService>();
        if (drag.GroupId == target.Id)
        {
            Controls.RowDragSort.Move(target.Items, target.Items.IndexOf(drag.Item), drop.InsertIndex);
        }
        else
        {
            var source = svc.GetAll().FirstOrDefault(g => g.Id == drag.GroupId);
            if (source == null || !source.Items.Remove(drag.Item)) return;
            target.Items.Insert(Math.Clamp(drop.InsertIndex, 0, target.Items.Count), drag.Item);
            svc.ReindexItems(source.Id);
        }
        svc.ReindexItems(target.Id);
        svc.Save();
        host.LoadGroups();
    }

    /// <summary>弹出菜单模式触发按钮</summary>
    private FrameworkElement BuildPopupTriggerButton(QuickGroup group)    {
        var triggerContent = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        triggerContent.Children.Add(new Emoji.Wpf.TextBlock { Text = $"{group.Name} ({group.Items.Count})", VerticalAlignment = VerticalAlignment.Center });
        triggerContent.Children.Add(new Emoji.Wpf.TextBlock { Text = "▾", FontSize = UiTokens.Font("tiny", 10), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 1, 0, 0), Opacity = 0.75 });

        var triggerBtn = new Button
        {
            Content = triggerContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(2),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = UiTokens.Font("body", 12),
            FontWeight = FontWeights.Normal,
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        // #694 同族：同 toggleBtn，挂自绘模板防主题部件兜底画框（accent 背景经 TemplateBinding 保留）
        triggerBtn.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        UiTokens.SetBrush(triggerBtn, Button.BackgroundProperty, "accent");

        var itemPopup = new Popup
        {
            PlacementTarget = triggerBtn,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true
        };

        var popupStack = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var item in group.Items)
            popupStack.Children.Add(widgetBuilder.BuildItemButton(item, group.Id, listMode: true, afterClick: () => itemPopup.IsOpen = false));
        AttachItemDragSort(popupStack, group, () => true);   // 弹出菜单恒为单列竖向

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
            MinWidth = 160,
            Child = popupScroll
        };
        UiTokens.SetBrush(popupBorder, Border.BackgroundProperty, "bg.panel");
        UiTokens.SetBrush(popupBorder, Border.BorderBrushProperty, "border");
        itemPopup.Child = popupBorder;

        triggerBtn.Click += (s, e) => { itemPopup.IsOpen = !itemPopup.IsOpen; };
        return triggerBtn;
    }

    /// <summary>增量增删项后刷新分组标题栏的项数计数</summary>
    internal void UpdateGroupTitleCount(string groupId)
    {
        var group = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == groupId);
        if (group == null) return;
        string title = $"{group.Name} ({group.Items.Count})";
        foreach (var child in host.Container.Children)
        {
            if (child is Border border && border.Tag as string == groupId && border.Child is StackPanel outerPanel)
            {
                foreach (var op in outerPanel.Children)
                {
                    if (op is DockPanel titleBar)
                    {
                        foreach (var tb in titleBar.Children)
                        {
                            if (tb is Emoji.Wpf.TextBlock titleText)
                            {
                                titleText.Text = title;
                                return;
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>将新增快捷项刷新到 UI：网格模式增量追加，列表/弹出模式整体重建</summary>
    internal void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel)
    {
        var group = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == groupId);
        if ((group?.DisplayMode ?? "grid") == "grid" && contentPanel != null)
        {
            contentPanel.Children.Add(widgetBuilder.BuildItemButton(newItem, groupId, listMode: false, largeIcon: true));
            UpdateGroupTitleCount(groupId);
            return;
        }
        host.RefreshGroupView();
    }
}
