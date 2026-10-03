using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SideDesk.Models;
using SideDesk.Windows;
using SideDesk.Controls;

namespace SideDesk.Services;

/**
 * QuickGroupUIService 文件级拆分（#90 批 1b）：Group Panel Building region。
 * 只是按文件减负——与宿主共享实例状态的事实未变，真正的状态提取见批 3 模式（NativeModePanel 同款教训）。
 */
public partial class QuickGroupUIService
{
        #region Group Panel Building

        private Border BuildGroupPanel(QuickGroup group)
        {
            // 切换「隐藏卡片外框」并重建当前视图（隐藏后去掉背景/边框/标题栏/内边距，不占位）
            void ToggleHideFrame()
            {
                group.HideFrame = !group.HideFrame;
                QuickGroupManager.UpdateGroup(group);
                QuickGroupManager.Save();
                if (!string.IsNullOrEmpty(_boundGroupId)) LoadSingleGroup(_boundGroupId);
                else LoadGroups();
            }

            var border = new Border
            {
                CornerRadius = new CornerRadius(group.HideFrame ? 0 : 4),
                Margin = new Thickness(0, 0, 0, group.HideFrame ? 8 : 5),
                Padding = new Thickness(group.HideFrame ? 0 : 2),
                Tag = group.Id
            };
            ApplyModuleBackground(border);

            var outerPanel = new StackPanel();

            // 标题栏
            var titleBar = new DockPanel { Margin = new Thickness(5, 3, 5, 3) };
            // 1:1 面板绑定模式（LoadSingleGroup）下本分组卡片即顶层面板：标题栏改挂「面板调序拖拽手柄」标记，
            // 由编辑模式下 NativeModePanel.AttachPanelDragHandlers（挂在面板容器上）识别并发起 PanelItemId 拖拽，
            // 从而支持与其他卡片调序、拖入/拖出置顶区；
            // 旧版多分组容器模式仍保留 Tag=group.Id（UpdateGroupTitleCount 与组间调序使用）
            bool panelBound = !string.IsNullOrEmpty(_boundGroupId);
            titleBar.Tag = panelBound ? ModuleControl.DragHandleTag : group.Id;
            if (panelBound && IsEditMode)
                titleBar.Cursor = Cursors.SizeAll;
            // 隐藏卡片外框时一并隐藏标题栏（不占位）
            if (group.HideFrame)
                titleBar.Visibility = Visibility.Collapsed;

            // 组间拖拽排序（仅旧版多分组容器模式；绑定模式下由外层面板调序拖拽接管，
            // QuickGroupId 拖拽在顶层不被识别，会造成「拖不动」的假死）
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

            // 右键菜单：编辑/删除整个快捷组
            titleBar.MouseRightButtonUp += (s, ev) =>
            {
                var rmenu = new ContextMenu();
                var editGrpItem = new MenuItem { Header = Framework.Lang.T("nativePanel.editShortcutGroup") };
                editGrpItem.Click += (s2, ev2) => ShowEditGroupDialog(group);
                rmenu.Items.Add(editGrpItem);
                var delItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteShortcutGroup") };
                delItem.Click += (s2, ev2) =>
                {
                    bool hasModules = group.ChildPanels != null && group.ChildPanels.Count > 0;
                    string message = hasModules
                        ? Framework.Lang.TF("nativePanel.deleteGroupWithModulesConfirm", group.Name, group.ChildPanels!.Count)
                        : Framework.Lang.TF("nativePanel.deleteGroupConfirmStraight", group.Name);
                    if (MessageBox.Show(message, Framework.Lang.T("common.confirm"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    {
                        QuickGroupManager.RemoveGroup(group.Id);
                        QuickGroupManager.Save();
                        _container.Children.Remove(border);
                        OnGroupDeleted?.Invoke(group.Id);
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
                Background = Brushes.Transparent, Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0), FontSize = 10, Padding = new Thickness(0)
            };
            DockPanel.SetDock(toggleBtn, Dock.Right);
            titleBar.Children.Add(toggleBtn);



            // 分组名（后缀显示包含的项数）
            var titleText = new Emoji.Wpf.TextBlock
            {
                Text = $"{group.Name} ({group.Items.Count})", Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), FontSize = 12,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0), Cursor = Cursors.Hand
            };
            titleBar.Children.Add(titleText);
            outerPanel.Children.Add(titleBar);

            // 显示模式：grid=大图标网格（默认）、list=单列列表、popup=弹出菜单
            bool isList = group.DisplayMode == "list";
            bool isPopup = group.DisplayMode == "popup";

            // 内容区（列表模式强制单列）；顶部对齐：限高宿主内不被均分行高拉伸，项与项紧凑排列
            // 注意：contentPanel 自身不随 IsExpanded 设 Collapsed——显隐统一由外层 contentHost 控制；
            // 否则「收起→视图重渲染→再展开」后 contentPanel 仍保持 Collapsed，内容区恒空
            // （标题计数正常但新增项不可见，重启全量渲染才恢复）
            var contentPanel = new UniformGrid
            {
                Columns = isList ? 1 : group.Columns,
                Tag = "content:" + group.Id,
                AllowDrop = true,
                VerticalAlignment = VerticalAlignment.Top
            };
            
            // 处理项拖放到分组空白区域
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
                    // 组内拖到空白区：移动到末尾并重新编号（落点在按钮上时由按钮自身处理插入位置）
                    var items = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == group.Id)?.Items;
                    var dragged = items?.FirstOrDefault(i => i.Id == draggedItemId);
                    if (dragged != null && items != null)
                    {
                        items.Remove(dragged);
                        items.Add(dragged);
                        QuickGroupManager.ReindexItems(group.Id);
                        QuickGroupManager.Save();
                        LoadGroups();
                    }
                    return;
                }

                // 跨分组：先取被拖项引用再移除（RemoveItem 后源列表已无该项，顺序颠倒会丢失项目）
                var sourceGroup = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == sourceGroupId);
                var draggedItem = sourceGroup?.Items.FirstOrDefault(i => i.Id == draggedItemId);
                if (draggedItem == null) return;

                QuickGroupManager.RemoveItem(sourceGroupId, draggedItemId);
                QuickGroupManager.AddItem(group.Id, draggedItem);
                QuickGroupManager.Save();
                LoadGroups();
            };

            // 内容区实际承载元素（可能被 ContentResizer 接管为限高宿主+手柄）；展开/收起隐藏整体，
            // 避免收起后宿主（尤其固定高度时）与卡片背景仍占位留白
            UIElement contentHost = contentPanel;

            titleText.MouseLeftButtonDown += (s, ev) =>
            {
                group.IsExpanded = !group.IsExpanded;
                contentHost.Visibility = group.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
                QuickGroupManager.UpdateGroup(group);
            };

            // 弹出菜单模式：用单个触发按钮（卡片名）代替项目网格，点击后弹出全部项
            if (isPopup)
            {
                outerPanel.Children.Add(BuildPopupTriggerButton(group));
            }
            else
            {
                foreach (var item in group.Items)
                {
                    contentPanel.Children.Add(BuildItemButton(item, group.Id, listMode: isList, largeIcon: !isList));
                }
            }
            
            // 渲染子卡片（便签、计时器等）
            if (group.ChildPanels != null && group.ChildPanels.Count > 0)
            {
                foreach (var childPanel in group.ChildPanels)
                {
                    var widget = BuildModuleWidget(childPanel, group.Id);
                    if (widget != null)
                    {
                        // 如果是Timer且SkipWrapper=true，直接添加到contentPanel
                        // 否则需要Wrap一下
                        contentPanel.Children.Add(widget);
                    }
                }
            }
            
            // 面板可调高：若注入了包装器，内容区交给它处理（限高宿主 + 手柄均在卡片内，背景连贯）
            if (ContentResizer != null) contentHost = ContentResizer(contentPanel);
            // 收起状态：整个内容宿主（含限高宿主/手柄）一并隐藏，卡片只留标题栏，不留背景空块
            if (!group.IsExpanded) contentHost.Visibility = Visibility.Collapsed;
            outerPanel.Children.Add(contentHost);
            border.Child = outerPanel;

            // 隐藏外框后标题栏与 ▼ 菜单不可见，为容器挂右键菜单，确保右键内容区仍可恢复外框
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

                // 添加子菜单
                var addSubMenu = new MenuItem { Header = Framework.Lang.T("common.add") };
                var miProg = new MenuItem { Header = Framework.Lang.T("settings.addProgram") };
                miProg.Click += (s2, ev2) => Dlgs.ShowAddItemDialog(group.Id, contentPanel, "program");
                addSubMenu.Items.Add(miProg);
                var miUrl = new MenuItem { Header = Framework.Lang.T("settings.addUrl") };
                miUrl.Click += (s2, ev2) => Dlgs.ShowAddItemDialog(group.Id, contentPanel, "url");
                addSubMenu.Items.Add(miUrl);
                var miWin = new MenuItem { Header = Framework.Lang.T("window.addWindow") };
                miWin.Click += (s2, ev2) => Dlgs.ShowPickWindowDialog(group.Id);
                addSubMenu.Items.Add(miWin);
                // 暂时隐藏「添加高级」入口（需要时取消注释恢复）
                // var miAdv = new MenuItem { Header = Framework.Lang.T("advanced.addAdvancedItem") };
                // miAdv.Click += (s2, ev2) => Dlgs.ShowAddItemDialog(group.Id, contentPanel, "advanced");
                // addSubMenu.Items.Add(miAdv);
                popup.Items.Add(addSubMenu);
                popup.Items.Add(new Separator());

                var expandItem = new MenuItem { Header = group.IsExpanded ? Framework.Lang.T("common.collapse") : Framework.Lang.T("common.expand") };
                expandItem.Click += (s2, ev2) =>
                {
                    group.IsExpanded = !group.IsExpanded;
                    contentHost.Visibility = group.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
                    QuickGroupManager.UpdateGroup(group);
                };
                popup.Items.Add(expandItem);
                popup.Items.Add(new Separator());

                // 编辑快捷组（分组名/列数/显示模式/所属团队，与右键标题栏入口同对话框；重命名已合并到此入口）
                var editGrpMenuItem = new MenuItem { Header = Framework.Lang.T("nativePanel.editShortcutGroup") };
                editGrpMenuItem.Click += (s2, ev2) => ShowEditGroupDialog(group);
                popup.Items.Add(editGrpMenuItem);

                var colItem = new MenuItem { Header = Framework.Lang.T("nativePanel.changeColumnCount") };
                for (int c = 1; c <= 4; c++)
                {
                    int col = c;
                    var mi = new MenuItem { Header = Framework.Lang.TF("nativePanel.columnCountValue", col), IsChecked = (group.Columns == col) };
                    mi.Click += (s2, ev2) => { group.Columns = col; if (group.DisplayMode != "list") contentPanel.Columns = col; QuickGroupManager.UpdateGroup(group); QuickGroupManager.Save(); };
                    colItem.Items.Add(mi);
                }
                popup.Items.Add(colItem);

                // 显示模式子菜单：大图标 / 列表 / 弹出菜单
                var displayItem = new MenuItem { Header = Framework.Lang.T("common.show") };
                var modeGrid = new MenuItem { Header = Framework.Lang.T("nativePanel.largeIcons"), IsCheckable = true, IsChecked = group.DisplayMode == "grid" };
                modeGrid.Click += (s2, ev2) => SetDisplayMode(group, "grid");
                displayItem.Items.Add(modeGrid);
                var modeList = new MenuItem { Header = Framework.Lang.T("common.list"), IsCheckable = true, IsChecked = group.DisplayMode == "list" };
                modeList.Click += (s2, ev2) => SetDisplayMode(group, "list");
                displayItem.Items.Add(modeList);
                var modePopup = new MenuItem { Header = Framework.Lang.T("common.popupMenu"), IsCheckable = true, IsChecked = group.DisplayMode == "popup" };
                modePopup.Click += (s2, ev2) => SetDisplayMode(group, "popup");
                displayItem.Items.Add(modePopup);
                popup.Items.Add(displayItem);
                popup.Items.Add(new Separator());

                var tileItem = new MenuItem { Header = Framework.Lang.T("nativePanel.tileWindows") };
                tileItem.Click += (s2, ev2) => TileGroupWindows(group);
                popup.Items.Add(tileItem);
                popup.Items.Add(new Separator());

                var hideFrameItem = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = group.HideFrame };
                hideFrameItem.Click += (s2, ev2) => ToggleHideFrame();
                popup.Items.Add(hideFrameItem);
                popup.Items.Add(new Separator());

                // 分享卡片（item 级分享）：已登录 + 窗口与卡片均已同步 + 非引用导入或允许再分享时才显示
                bool canShareGroup = !string.IsNullOrEmpty(group.Panel.ServerId)
                    && !string.IsNullOrEmpty(OwnerWindowConfig?.ServerId)
                    && !string.IsNullOrEmpty(((App)Application.Current).AppSettings.AccountToken)
                    && (group.Panel.ShareMode != "reference" || group.Panel.AllowReShare);
                if (canShareGroup)
                {
                    var shareGroupItem = new MenuItem { Header = Framework.Lang.T("nativePanel.shareModule") };
                    shareGroupItem.Click += (s2, ev2) => ShareGroup_Click(group);
                    popup.Items.Add(shareGroupItem);
                    popup.Items.Add(new Separator());
                }

                var deleteItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteShortcutGroup") };
                deleteItem.Click += (s2, ev2) =>
                {
                    bool hasModules = group.ChildPanels != null && group.ChildPanels.Count > 0;
                    string message;
                    if (hasModules)
                    {
                        int count = group.ChildPanels!.Count;
                        message = Framework.Lang.TF("nativePanel.deleteGroupWithModulesConfirm", group.Name, count);
                    }
                    else
                    {
                        message = Framework.Lang.TF("nativePanel.deleteGroupConfirmStraight", group.Name);
                    }

                    if (MessageBox.Show(message, Framework.Lang.T("common.confirm"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    {
                        QuickGroupManager.RemoveGroup(group.Id);
                        QuickGroupManager.Save();
                        _container.Children.Remove(border);
                        OnGroupDeleted?.Invoke(group.Id);
                    }
                };
                popup.Items.Add(deleteItem);

                popup.PlacementTarget = toggleBtn;
                popup.Placement = PlacementMode.Bottom;
                popup.IsOpen = true;
            };



            return border;
        }

        /// <summary>弹出菜单模式：构建以分组名为文字的触发按钮，点击后弹出包含全部快捷项的浮层。</summary>
        /// <remarks>WPF 默认 MenuItem 模板无法为每个菜单项干净地呈现自定义背景色，故改用 Popup + 真实按钮列表（类似菜单）。</remarks>
        private FrameworkElement BuildPopupTriggerButton(QuickGroup group)
        {
            // 按钮内容：分组名（后缀显示包含的项数）+ 下拉箭头（提示可展开）
            var triggerContent = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            triggerContent.Children.Add(new Emoji.Wpf.TextBlock { Text = $"{group.Name} ({group.Items.Count})", VerticalAlignment = VerticalAlignment.Center });
            triggerContent.Children.Add(new Emoji.Wpf.TextBlock { Text = "▾", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 1, 0, 0), Opacity = 0.75 });

            var triggerBtn = new Button
            {
                Content = triggerContent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(2),
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 12,
                // 弹出菜单模式的触发按钮用标准字重（不加粗）：它与列表项同属"快捷项"入口，加粗会与列表/弹出项的常规字重不一致
                FontWeight = FontWeights.Normal,
                Background = (Brush)Application.Current.FindResource("BrushAccent"),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };

            var itemPopup = new Popup
            {
                PlacementTarget = triggerBtn,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true
            };

            var popupStack = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var item in group.Items)
            {
                popupStack.Children.Add(BuildItemButton(item, group.Id, listMode: true, afterClick: () => itemPopup.IsOpen = false));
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
                Background = (Brush)Application.Current.FindResource("BrushBG"),
                BorderBrush = (Brush)Application.Current.FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4),
                MinWidth = 160,
                Child = popupScroll
            };
            itemPopup.Child = popupBorder;

            triggerBtn.Click += (s, e) => { itemPopup.IsOpen = !itemPopup.IsOpen; };

            return triggerBtn;
        }

        /// <summary>切换分组显示模式并重建视图。</summary>
        private void SetDisplayMode(QuickGroup group, string mode)
        {
            group.DisplayMode = mode;
            QuickGroupManager.UpdateGroup(group);
            QuickGroupManager.Save();
            RefreshGroupView();
        }

        /// <summary>重建当前分组视图（显示模式切换、增删项后使用）。</summary>
        private void RefreshGroupView()
        {
            if (!string.IsNullOrEmpty(_boundGroupId)) LoadSingleGroup(_boundGroupId);
            else LoadGroups();
        }

        /// <summary>增量增删项后刷新分组标题栏的项数计数（网格模式不重建视图，标题需手动更新）。</summary>
        private void UpdateGroupTitleCount(string groupId)
        {
            var group = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == groupId);
            if (group == null) return;
            string title = $"{group.Name} ({group.Items.Count})";
            foreach (var child in _container.Children)
            {
                if (child is Border border && border.Tag as string == groupId && border.Child is StackPanel outerPanel)
                {
                    foreach (var op in outerPanel.Children)
                    {
                        // 结构化匹配：outerPanel 内唯一的 DockPanel 即标题栏
                        // （绑定模式下 titleBar.Tag 为 panelDragHandle 拖拽手柄标记，不再等于 groupId）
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

        /// <summary>将新增快捷项刷新到 UI：网格模式增量追加到 contentPanel，列表/弹出模式整体重建视图。</summary>
        private void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel)
        {
            var group = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == groupId);
            if ((group?.DisplayMode ?? "grid") == "grid" && contentPanel != null)
            {
                // 图标模式(grid)下新增项必须走大图标渲染，与全量渲染(largeIcon:!isList)保持一致；
                // 否则无图标项只渲染名称、按钮变矮在 UniformGrid 里顶部对齐“塌下去”，重启全量渲染才恢复
                contentPanel.Children.Add(BuildItemButton(newItem, groupId, listMode: false, largeIcon: true));
                UpdateGroupTitleCount(groupId);
                return;
            }
            RefreshGroupView();
        }

        /// <summary>分享快捷组卡片（item 级分享）：确保卡片已同步后弹出创建分享对话框。
        /// 与 NativeModePanel.ShareModule_Click 逻辑一致，复用 ThemedMessageBox.ShowCreateShareDialog。</summary>
        private async void ShareGroup_Click(QuickGroup group)
        {
            var panel = group.Panel;
            var barServerId = OwnerWindowConfig?.ServerId;

            // 卡片还没有 ServerId：先确保窗口已同步，再创建卡片 ServerId
            if (string.IsNullOrEmpty(panel.ServerId))
            {
                if (string.IsNullOrEmpty(barServerId))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.windowNotSynced"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var newId = await Composition.AppContainer.Resolve<CloudSyncService>().EnsureItemServerIdAsync(panel, barServerId);
                if (string.IsNullOrEmpty(newId))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.moduleSyncFailedCannot"), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            ThemedMessageBox.ShowCreateShareDialog(OwnerWindow, barServerId!, panel.ServerId, Framework.Lang.T("nativePanel.shareModule"));
        }

        #endregion
}
