using System;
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

        // 分组名
        var titleText = new Emoji.Wpf.TextBlock
        {
            Text = $"{group.Name} ({group.Items.Count})",
            FontSize = UiTokens.Font("body", 12),
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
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

        contentPanel.DragOver += (s, ev) =>
        {
            if (ev.Data.GetDataPresent("QuickItemId"))
            {
                ev.Effects = DragDropEffects.Move;
                ev.Handled = true;
            }
        };

        contentPanel.Drop += (s, ev) =>
        {
            if (!ev.Data.GetDataPresent("QuickItemId")) return;
            ev.Handled = true;
            string draggedItemId = (string)ev.Data.GetData("QuickItemId");
            string sourceGroupId = (string)ev.Data.GetData("QuickItemGroupId");

            if (sourceGroupId == group.Id)
            {
                var items = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == group.Id)?.Items;
                var dragged = items?.FirstOrDefault(i => i.Id == draggedItemId);
                if (dragged != null && items != null)
                {
                    items.Remove(dragged);
                    items.Add(dragged);
                    Composition.AppContainer.Resolve<QuickGroupService>().ReindexItems(group.Id);
                    Composition.AppContainer.Resolve<QuickGroupService>().Save();
                    host.LoadGroups();
                }
                return;
            }

            var sourceGroup = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == sourceGroupId);
            var draggedItem = sourceGroup?.Items.FirstOrDefault(i => i.Id == draggedItemId);
            if (draggedItem == null) return;
            Composition.AppContainer.Resolve<QuickGroupService>().RemoveItem(sourceGroupId, draggedItemId);
            Composition.AppContainer.Resolve<QuickGroupService>().AddItem(group.Id, draggedItem);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.LoadGroups();
        };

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

    /// <summary>弹出菜单模式触发按钮</summary>
    private FrameworkElement BuildPopupTriggerButton(QuickGroup group)
    {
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
