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

namespace SideDesk.Services
{
    /// <summary>
    /// 快捷项/分组 UI 管理服务
    /// 负责构建分组UI、项按钮、拖拽排序、打开/关闭窗口等
    /// </summary>
    public partial class QuickGroupUIService
    {
        // ---- 对话框群（#90 批 1 从本类 Dialogs region 迁出到 Views/）----
        // 用窄接口把服务私有能力显式暴露给 UI，而不是让 UI 直接抓服务状态
        private Views.QuickGroupDialogs? _dialogs;
        private Views.QuickGroupDialogs Dlgs => _dialogs ??= new Views.QuickGroupDialogs(new DialogHostAdapter(this));

        /// <summary>对话框群与宿主之间的窄契约适配器（只转发真正需要的 5 个成员）</summary>
        private sealed class DialogHostAdapter(QuickGroupUIService svc) : Views.IQuickGroupDialogHost
        {
            public Window? OwnerWindow => svc.OwnerWindow;
            public void LoadGroups() => svc.LoadGroups();
            public void RefreshGroupView() => svc.RefreshGroupView();
            public void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel) => svc.AddNewItemToUI(newItem, groupId, contentPanel);
            public object BuildItemContent(QuickItem item, HorizontalAlignment align) => svc.BuildItemContent(item, align);
            public void TrackWindowHandle(IntPtr hwnd) => svc._quickItemHandles.Add(hwnd);
        }

        private readonly StackPanel _container;
        private readonly Dispatcher _dispatcher;
        private Border? _dragIndicator;
        private readonly HashSet<IntPtr> _quickItemHandles = new();
        private readonly List<ItemButtonRef> _itemButtonRefs = new();
        private DispatcherTimer? _foregroundWatcher;
        private DispatcherTimer? _longTermWatcher;

        /// <summary>
        /// 本服务实例绑定的分组 Id（1:1 面板绑定模式）。
        /// 为 null 表示未绑定特定分组（显示全部分组，拖入落到默认分组）。
        /// 用于让拖入的文件落到当前窗口/面板对应的分组，而不是永远落到默认分组。
        /// </summary>
        private string? _boundGroupId;

        private static readonly Brush ActiveHighlightBorder =
            new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x00));
        private static Brush InactiveForeground =>
            (Brush)Application.Current.FindResource("BrushTextSec");

        /// <summary>
        /// 为卡片容器应用主题背景色（显式获取资源，确保每次创建时使用当前主题）
        /// </summary>
        private static void ApplyModuleBackground(Border border)
        {
            border.Background = (Brush)Application.Current.FindResource("BrushInputBG");
        }

        /// <summary>
        /// 为卡片容器应用主题背景色（StackPanel 等无 Background 属性的容器，用 Border 包裹）
        /// </summary>
        private static Border WrapWithThemeBackground(FrameworkElement content)
        {
            var wrapper = new Border
            {
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 0, 5),
                Padding = new Thickness(2),
                Child = content
            };
            wrapper.Background = (Brush)Application.Current.FindResource("BrushInputBG");
            return wrapper;
        }

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        /// <summary>请求主窗口作为对话框的 Owner</summary>
        public Window? OwnerWindow { get; set; }

        /// <summary>本服务所属的窗口配置（新建快捷面板时的落位窗口）</summary>
        public WindowConfig? OwnerWindowConfig { get; set; }

        /// <summary>分组被删除时触发，参数为 groupId；用于 1:1 面板绑定模式下通知上层移除 PanelItem</summary>
        public Action<string>? OnGroupDeleted { get; set; }

        /// <summary>宿主面板是否处于编辑模式（NativeModePanel 构建 widget 时设置；绑定模式下标题栏显示移动光标）</summary>
        public bool IsEditMode { get; set; }

        /// <summary>
        /// 面板可调高包装注入点（由 NativeModePanel 设置）：接管分组卡片内的内容区（contentPanel），
        /// 返回实际放入卡片的内容（限高滚动宿主 + 编辑模式手柄），使手柄位于卡片内底部、背景连贯。
        /// </summary>
        public Func<UIElement, UIElement>? ContentResizer { get; set; }

        public QuickGroupUIService(StackPanel container)
        {
            _container = container;
            _dispatcher = container.Dispatcher;
            // 构建时间戳埋点：日志里一眼确认跑的是哪个二进制（排除旧 exe 被文件锁挡住未更新的假验证）
            LogDebug($"service start: build={BuildStamp()} instance=0x{GetHashCode():X}");
        }

        /// <summary>当前程序集的构建（写入）时间，用于诊断日志标识二进制版本</summary>
        private static string BuildStamp()
        {
            try
            {
                var path = System.Reflection.Assembly.GetExecutingAssembly().Location;
                return System.IO.File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch { return "unknown"; }
        }

        #region Public API

        /// <summary>加载所有分组到 UI</summary>
        public void LoadGroups()
        {
            LogDebug("rebuild: LoadGroups");
            // 分组已改为面板自有数据：绑定模式只渲染本面板的分组，
            // 避免把其他窗口/面板的快捷面板误渲染进当前容器
            if (!string.IsNullOrEmpty(_boundGroupId))
            {
                LoadSingleGroup(_boundGroupId);
                return;
            }
            _boundGroupId = null;
            _container.Children.Clear();
            _itemButtonRefs.Clear();
            var groups = QuickGroupManager.GetAll();
            foreach (var group in groups)
            {
                _container.Children.Add(BuildGroupPanel(group));
            }

            // 配置容器接受拖放
            _container.AllowDrop = true;
            _dragIndicator = new Border
            {
                Height = 3,
                Background = Brushes.DodgerBlue,
                Margin = new Thickness(0, 2, 0, 2),
                Visibility = Visibility.Collapsed,
                Tag = "__indicator__"
            };
            _container.DragOver += GroupContainer_DragOver;
            _container.DragLeave += (s, ev) => HideDragIndicator();
            _container.Drop += GroupContainer_Drop;

            EnsureForegroundWatcher();
            EnsureLongTermWatcher();
        }

        /// <summary>仅加载指定分组到 UI（1:1 面板绑定模式）</summary>
        public void LoadSingleGroup(string groupId)
        {
            LogDebug($"rebuild: LoadSingleGroup {groupId}");
            _boundGroupId = groupId;
            _container.Children.Clear();
            _itemButtonRefs.Clear();
            var group = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == groupId);
            if (group != null)
            {
                _container.Children.Add(BuildGroupPanel(group));
            }

            // 配置容器接受拖放
            _container.AllowDrop = true;
            _dragIndicator = new Border
            {
                Height = 3,
                Background = Brushes.DodgerBlue,
                Margin = new Thickness(0, 2, 0, 2),
                Visibility = Visibility.Collapsed,
                Tag = "__indicator__"
            };
            _container.DragOver += GroupContainer_DragOver;
            _container.DragLeave += (s, ev) => HideDragIndicator();
            _container.Drop += GroupContainer_Drop;

            EnsureForegroundWatcher();
            EnsureLongTermWatcher();
        }

        /// <summary>显示添加分组对话框</summary>
        public void ShowAddGroupDialog()
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.addGroup"),
                Width = 350, Height = 200,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Owner = OwnerWindow
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 15, 10, 5) };
            namePanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.nameLabel"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), VerticalAlignment = VerticalAlignment.Center, Width = 50 });
            var nameBox = new TextBox { Width = 220, Text = Framework.Lang.T("nativePanel.newGroup") };
            namePanel.Children.Add(nameBox);
            Grid.SetRow(namePanel, 0);
            grid.Children.Add(namePanel);

            var colPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 5, 10, 5) };
            colPanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.columnCountLabel"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), VerticalAlignment = VerticalAlignment.Center, Width = 50 });
            var colCombo = new ComboBox { Width = 100 };
            colCombo.Items.Add(Framework.Lang.T("nativePanel.1Column")); colCombo.Items.Add(Framework.Lang.T("nativePanel.2Columns"));
            colCombo.Items.Add(Framework.Lang.T("nativePanel.3Columns")); colCombo.Items.Add(Framework.Lang.T("nativePanel.4Columns"));
            colCombo.SelectedIndex = 0;
            colPanel.Children.Add(colCombo);
            Grid.SetRow(colPanel, 1);
            grid.Children.Add(colPanel);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 15, 10, 10) };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0) };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70 };
            okBtn.Click += (s, ev) =>
            {
                string name = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(name)) { MessageBox.Show(Framework.Lang.T("settings.pleaseEnterAName")); return; }
                var group = new QuickGroup { Name = name, Columns = colCombo.SelectedIndex + 1 };
                QuickGroupManager.AddGroup(group, OwnerWindowConfig);
                QuickGroupManager.Save();
                _container.Children.Add(BuildGroupPanel(group));
                dialog.Close();
            };
            cancelBtn.Click += (s, ev) => dialog.Close();
            btnPanel.Children.Add(okBtn); btnPanel.Children.Add(cancelBtn);
            Grid.SetRow(btnPanel, 2);
            grid.Children.Add(btnPanel);

            dialog.Content = grid;
            dialog.ShowDialog();
        }

        /// <summary>编辑快捷组对话框：分组名 / 列数 / 显示模式 / 所属团队（右键标题栏与 ▼ 菜单的“编辑快捷组”入口）</summary>
        private void ShowEditGroupDialog(QuickGroup group)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editShortcutGroup"),
                Width = 360,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Owner = OwnerWindow
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var radioStyle = (Style)Application.Current.FindResource("DarkRadioButtonStyle");
            var root = new StackPanel { Margin = new Thickness(20) };

            // 分组名
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.groupName"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var nameBox = new TextBox { Text = group.Name, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(nameBox);

            // 列数
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.columnCount"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 14, 0, 6)
            });
            int selectedCol = Math.Clamp(group.Columns, 1, 4);
            var colPanel = new StackPanel { Orientation = Orientation.Horizontal };
            for (int c = 1; c <= 4; c++)
            {
                int col = c;
                var r = new RadioButton
                {
                    Content = Framework.Lang.TF("nativePanel.columnCountValue", col),
                    Style = radioStyle,
                    IsChecked = col == selectedCol,
                    Margin = new Thickness(0, 0, 16, 0)
                };
                r.Checked += (s, ev) => selectedCol = col;
                colPanel.Children.Add(r);
            }
            root.Children.Add(colPanel);

            // 显示模式
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.displayMode"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 14, 0, 6)
            });
            string selectedMode = group.DisplayMode ?? "grid";
            var modePanel = new StackPanel { Orientation = Orientation.Horizontal };
            var modes = new[] { ("grid", Framework.Lang.T("nativePanel.largeIcons")), ("list", Framework.Lang.T("common.list")), ("popup", Framework.Lang.T("common.popupMenu")) };
            foreach (var (modeKey, modeLabel) in modes)
            {
                var r = new RadioButton
                {
                    Content = modeLabel,
                    Style = radioStyle,
                    IsChecked = modeKey == selectedMode,
                    Margin = new Thickness(0, 0, 16, 0)
                };
                r.Checked += (s, ev) => selectedMode = modeKey;
                modePanel.Children.Add(r);
            }
            root.Children.Add(modePanel);

            // 所属团队（个人 + 团队列表，异步加载）
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.affiliatedTeam"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 14, 0, 6)
            });
            var teamCombo = new ComboBox
            {
                Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle"),
                IsEditable = false
            };
            teamCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.personal"), Tag = (string?)null });
            teamCombo.SelectedIndex = 0;
            root.Children.Add(teamCombo);

            // 异步拉取团队列表，加载完成后恢复当前所属团队的选中项
            string? pendingTeamId = group.TeamId;
            _ = Task.Run(async () =>
            {
                try
                {
                    var teams = await TeamService.Instance.ListTeamsAsync();
                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (teamCombo.Items.Count > 1) return; // 已加载过，避免重复
                        if (teams != null)
                        {
                            foreach (var t in teams)
                                teamCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                        }
                        if (!string.IsNullOrEmpty(pendingTeamId))
                        {
                            for (int i = 1; i < teamCombo.Items.Count; i++)
                            {
                                if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == pendingTeamId)
                                { teamCombo.SelectedIndex = i; break; }
                            }
                        }
                    });
                }
                catch { }
            });

            // 按钮
            var btnPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 20, 0, 0)
            };
            var cancelBtn = new Button
            {
                Content = Framework.Lang.T("common.cancel"),
                Style = (Style)Application.Current.FindResource("StandardButtonStyle"),
                Margin = new Thickness(0, 0, 10, 0)
            };
            cancelBtn.Click += (s, ev) => dialog.Close();
            var okBtn = new Button
            {
                Content = Framework.Lang.T("common.save"),
                Style = (Style)Application.Current.FindResource("PrimaryButtonStyle")
            };
            okBtn.Click += (s, ev) =>
            {
                string name = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(name)) { MessageBox.Show(Framework.Lang.T("nativePanel.enterGroupName")); return; }
                group.Name = name;
                group.Columns = selectedCol;
                group.DisplayMode = selectedMode;
                // 所属团队：选中“个人”（Tag=null）则清空团队标识
                var selTeam = teamCombo.SelectedItem as ComboBoxItem;
                group.TeamId = selTeam?.Tag as string;
                group.TeamName = string.IsNullOrEmpty(group.TeamId) ? null : selTeam?.Content?.ToString();
                group.OwnerType = string.IsNullOrEmpty(group.TeamId) ? "personal" : "team";
                QuickGroupManager.UpdateGroup(group);
                QuickGroupManager.Save();
                dialog.Close();
                RefreshGroupView();
            };
            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(okBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        /// <summary>弹出「+」菜单（添加分组/程序/网址/窗口）</summary>
        public void ShowAddMenu(Button target)
        {
            var menu = new ContextMenu();

            var addGroupItem = new MenuItem { Header = Framework.Lang.T("nativePanel.addGroup") };
            addGroupItem.Click += (s, ev) => ShowAddGroupDialog();
            menu.Items.Add(addGroupItem);
            menu.Items.Add(new Separator());

            var addProgItem = new MenuItem { Header = Framework.Lang.T("settings.addProgram") };
            addProgItem.Click += (s, ev) => Dlgs.AddItemToDefaultGroup("program");
            menu.Items.Add(addProgItem);

            var addUrlItem = new MenuItem { Header = Framework.Lang.T("settings.addUrl") };
            addUrlItem.Click += (s, ev) => Dlgs.AddItemToDefaultGroup("url");
            menu.Items.Add(addUrlItem);

            var addWinItem = new MenuItem { Header = Framework.Lang.T("window.addWindow") };
            addWinItem.Click += (s, ev) => Dlgs.ShowPickWindowDialog(null);
            menu.Items.Add(addWinItem);

            // 暂时隐藏「添加高级」入口（需要时取消注释恢复）
            // var addAdvItem = new MenuItem { Header = Framework.Lang.T("advanced.addAdvancedItem") };
            // addAdvItem.Click += (s, ev) => Dlgs.AddItemToDefaultGroup("advanced");
            // menu.Items.Add(addAdvItem);

            menu.PlacementTarget = target;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        /// <summary>弹出快捷添加菜单（网页/程序/窗口），用于右键菜单直接添加</summary>
        public void ShowAddShortcutMenu(UIElement target)
        {
            var menu = new ContextMenu();

            var addUrlItem = new MenuItem { Header = Framework.Lang.T("common.web") };
            addUrlItem.Click += (s, ev) => Dlgs.AddItemToDefaultGroup("url");
            menu.Items.Add(addUrlItem);

            var addProgItem = new MenuItem { Header = Framework.Lang.T("common.program") };
            addProgItem.Click += (s, ev) => Dlgs.AddItemToDefaultGroup("program");
            menu.Items.Add(addProgItem);

            var addWinItem = new MenuItem { Header = Framework.Lang.T("common.window") };
            addWinItem.Click += (s, ev) => Dlgs.ShowPickWindowDialog(null);
            menu.Items.Add(addWinItem);

            // 暂时隐藏「添加高级」入口（需要时取消注释恢复）
            // var addAdvItem = new MenuItem { Header = Framework.Lang.T("advanced.advancedItem") };
            // addAdvItem.Click += (s, ev) => Dlgs.AddItemToDefaultGroup("advanced");
            // menu.Items.Add(addAdvItem);

            menu.PlacementTarget = target;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        /// <summary>弹出快捷添加菜单（网页/程序/窗口），添加到指定分组</summary>
        public void ShowAddShortcutMenuForGroup(UIElement target, string groupId)
        {
            var menu = new ContextMenu();

            var addUrlItem = new MenuItem { Header = Framework.Lang.T("common.web") };
            addUrlItem.Click += (s, ev) => Dlgs.ShowAddItemDialog(groupId, null, "url");
            menu.Items.Add(addUrlItem);

            var addProgItem = new MenuItem { Header = Framework.Lang.T("common.program") };
            addProgItem.Click += (s, ev) => Dlgs.ShowAddItemDialog(groupId, null, "program");
            menu.Items.Add(addProgItem);

            var addWinItem = new MenuItem { Header = Framework.Lang.T("common.window") };
            addWinItem.Click += (s, ev) => Dlgs.ShowPickWindowDialog(groupId);
            menu.Items.Add(addWinItem);

            // 暂时隐藏「添加高级」入口（需要时取消注释恢复）
            // var addAdvItem = new MenuItem { Header = Framework.Lang.T("advanced.advancedItem") };
            // addAdvItem.Click += (s, ev) => Dlgs.ShowAddItemDialog(groupId, null, "advanced");
            // menu.Items.Add(addAdvItem);

            menu.PlacementTarget = target;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        /// <summary>弹出分组名称输入对话框，创建分组并返回 groupId；取消返回 null</summary>
        public string ShowCreateGroupDialog()
        {
            string? resultId = null;

            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.newShortcut"),
                Width = 340, Height = 170,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Owner = OwnerWindow
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 15, 10, 5) };
            namePanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.groupNameLabel"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), VerticalAlignment = VerticalAlignment.Center, Width = 60 });
            var nameBox = new TextBox { Width = 220 };
            namePanel.Children.Add(nameBox);
            Grid.SetRow(namePanel, 0);
            grid.Children.Add(namePanel);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 15, 10, 10) };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0) };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70 };
            okBtn.Click += (s, ev) =>
            {
                string name = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(name)) { MessageBox.Show(Framework.Lang.T("nativePanel.enterGroupNameFull")); return; }
                var group = new QuickGroup { Name = name, Columns = 2 };
                QuickGroupManager.AddGroup(group, OwnerWindowConfig);
                QuickGroupManager.Save();
                resultId = group.Id;
                dialog.Close();
            };
            cancelBtn.Click += (s, ev) => dialog.Close();
            btnPanel.Children.Add(okBtn); btnPanel.Children.Add(cancelBtn);
            Grid.SetRow(btnPanel, 1);
            grid.Children.Add(btnPanel);

            dialog.Content = grid;
            dialog.ShowDialog();

            return resultId!;
        }

        /// <summary>
        /// 退出时是否关闭快捷窗口（App.CloseAll 弹窗后设置）：
        /// true=全部关闭（含任务栏可见项），false=全部保留，null=旧行为（仅关非任务栏窗口，未经弹窗的退出路径）。
        /// 长期窗口是接管的既有外部窗口，非 SideDesk 打开，任何情况下都不在退出时关闭。
        /// </summary>
        public static bool? ExitCloseQuickWindows { get; set; }

        /// <summary>停止所有定时器和清理资源</summary>
        public void Shutdown()
        {
            _foregroundWatcher?.Stop();
            _longTermWatcher?.Stop();

            // 保存分组
            try { QuickGroupManager.RemoveTransientWindowItems(); } catch { }
            QuickGroupManager.Save();

            // 收集不关闭的句柄：长期窗口永远保留；未经弹窗确认时（null）沿用旧行为保留任务栏可见窗口
            var preserveHandles = new HashSet<IntPtr>();
            try
            {
                foreach (var grp in QuickGroupManager.GetAll())
                {
                    if (grp?.Items == null) continue;
                    foreach (var it in grp.Items)
                    {
                        if (it == null || it.WindowHandle == IntPtr.Zero) continue;
                        if (it.IsLongTermWindow)
                            preserveHandles.Add(it.WindowHandle);
                        else if (ExitCloseQuickWindows == null && it.ShowInTaskbar)
                            preserveHandles.Add(it.WindowHandle);
                    }
                }
            }
            catch { }

            // 用户选择「不关闭直接退出」时跳过关窗；否则关闭未被保留的存活窗口
            if (ExitCloseQuickWindows != false)
            {
                foreach (var handle in _quickItemHandles)
                {
                    if (preserveHandles.Contains(handle)) continue;
                    if (NativeMethods.IsWindow(handle))
                    {
                        NativeMethods.SendMessage(handle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    }
                }
            }
            _quickItemHandles.Clear();
        }

        /// <summary>
        /// 仅停止后台监视计时器（不关闭任何窗口）。
        /// 用于面板重新渲染/窗口切换时释放旧服务实例的计时器，避免定时器泄漏，
        /// 也避免旧实例继续被拖放路由引用。
        /// </summary>
        public void StopWatchers()
        {
            _foregroundWatcher?.Stop();
            _foregroundWatcher = null;
            _longTermWatcher?.Stop();
            _longTermWatcher = null;
        }

        /// <summary>处理文件/URL 拖入</summary>
        public void HandleDrop(DragEventArgs e)
        {
            if (e.Data.GetDataPresent("QuickGroupId")) return; // 内部拖拽不处理

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                // 优先写入本面板绑定的分组；未绑定时才落到默认分组
                string groupId = _boundGroupId ?? QuickGroupManager.GetOrCreateDefaultGroup();
                foreach (string file in files)
                {
                    var item = new QuickItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Type = "program",
                        Target = file,
                        UseAppMode = false
                    };
                    QuickGroupManager.AddItem(groupId, item);
                }
                QuickGroupManager.Save();
                RefreshAfterDrop();
            }
            else if (e.Data.GetDataPresent(DataFormats.UnicodeText))
            {
                string text = (string)e.Data.GetData(DataFormats.UnicodeText);
                if (text.StartsWith("http://") || text.StartsWith("https://"))
                {
                    string groupId = _boundGroupId ?? QuickGroupManager.GetOrCreateDefaultGroup();
                    var item = new QuickItem
                    {
                        Name = text.Length > 30 ? text.Substring(0, 30) + "..." : text,
                        Type = "url",
                        Target = text,
                        UseAppMode = true
                    };
                    QuickGroupManager.AddItem(groupId, item);
                    QuickGroupManager.Save();
                    RefreshAfterDrop();
                }
            }
            e.Handled = true;
        }

        /// <summary>处理 DragOver</summary>
        public void HandleDragOver(DragEventArgs e)
        {
            if (e.Data.GetDataPresent("QuickGroupId")) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        /// <summary>
        /// 拖入完成后刷新 UI：保持与当前绑定模式一致，
        /// 避免 1:1 绑定面板调用 LoadGroups 后错误地显示全部分组。
        /// </summary>
        private void RefreshAfterDrop()
        {
            if (_boundGroupId != null)
                LoadSingleGroup(_boundGroupId);
            else
                LoadGroups();
        }

        #endregion



        #region Item Actions

        private void OpenQuickItem(QuickItem item)
        {
            try
            {
                // 自愈：面板重建/窗口切换可能停掉本实例的前台监视计时器（StopWatchers），
                // 导致「切换到已有窗口」后高亮不刷新；每次打开项时幂等重启
                EnsureForegroundWatcher();

                if (item.Type == "advanced")
                {
                    _ = AdvancedActionService.ExecuteAsync(item);
                    return;
                }

                if (TryActivateExistingWindow(item))
                {
                    // 激活后前台切换需要一点时间生效：延迟补刷高亮，不单纯依赖 700ms 计时器
                    ScheduleHighlightRefresh();
                    return;
                }

                if (item.Type == "program")
                {
                    var psi = new ProcessStartInfo();
                    string target = item.Target ?? "";
                    int spaceIdx = target.IndexOf(' ');
                    if (spaceIdx > 0 && !File.Exists(target))
                    {
                        psi.FileName = target.Substring(0, spaceIdx);
                        psi.Arguments = target.Substring(spaceIdx + 1);
                    }
                    else
                    {
                        psi.FileName = target;
                    }
                    if (!string.IsNullOrEmpty(item.LaunchArgs))
                    {
                        psi.Arguments = string.IsNullOrEmpty(psi.Arguments)
                            ? item.LaunchArgs
                            : psi.Arguments + " " + item.LaunchArgs;
                    }
                    psi.UseShellExecute = true;
                    var proc = Process.Start(psi);
                    if (proc != null) TrackProcessMainWindow(item, proc);
                }
                else
                {
                    // URL
                    LogDebug($"open url: item={item.Name} target={item.Target} appMode={item.UseAppMode} builtin={item.UseBuiltinBrowser} browserId={item.BrowserId} profileId={item.ProfileId} exeId={item.BrowserExeId} legacyProfileId={item.BrowserProfileId}");

                    // 内置 WebView2 弹窗打开（#57）：页内悬浮复制/分享按钮，不走外部浏览器链路
                    if (item.UseBuiltinBrowser)
                    {
                        var popup = new Windows.WebViewWindow(item.Target, item.Name, enableFloatBar: true);
                        popup.Show();
                        return;
                    }
                    // 优先检查 ProgramRegistry 浏览器配置
                    if (!string.IsNullOrEmpty(item.BrowserId))
                    {
                        var app = (App)Application.Current;
                        var browser = app.ProgramRegistry.GetBrowserById(item.BrowserId);
                        if (browser != null && File.Exists(browser.ExePath))
                        {
                            string args = item.Target ?? "";
                            string regProfileArgs = "";

                            if (!string.IsNullOrEmpty(item.ProfileId))
                            {
                                var profile = app.ProgramRegistry.GetProfileById(item.BrowserId, item.ProfileId);
                                if (profile != null && !string.IsNullOrEmpty(profile.Directory))
                                {
                                    regProfileArgs = $" --user-data-dir=\"{profile.Directory}\"";
                                }
                            }

                            if (item.UseAppMode)
                            {
                                args = $"--app={item.Target}" + regProfileArgs;
                            }
                            else
                            {
                                // 非 App 模式：必须加 --new-window 强制新窗口打开，避免命中已运行浏览器的现有标签/窗口
                                args = BuildNewWindowFlag(browser.ExePath) + " " + (item.Target ?? "") + regProfileArgs;
                            }

                            LaunchBrowserAndTrack(item, browser.ExePath, args);
                            return;
                        }
                    }

                    // 回退到原有 BrowserProfileManager 逻辑
                    string? browserExe = null;
                    var exeEntry = BrowserProfileManager.GetExeById(item.BrowserExeId);
                    if (exeEntry != null && !string.IsNullOrEmpty(exeEntry.ExePath))
                        browserExe = exeEntry.ExePath;

                    bool hasProfile = false;
                    string profileArgs = "";
                    var profileEntry = BrowserProfileManager.GetProfileById(item.BrowserProfileId);
                    if (profileEntry != null && !string.IsNullOrEmpty(profileEntry.UserDataDir))
                    {
                        hasProfile = true;
                        profileArgs = $" --user-data-dir=\"{profileEntry.UserDataDir}\"";
                    }

                    // 需要用特定浏览器启动的情况：App模式 或 指定了profile
                    bool needSpecificBrowser = item.UseAppMode || hasProfile;

                    if (needSpecificBrowser)
                    {
                        // 确定浏览器完整路径
                        if (string.IsNullOrEmpty(browserExe))
                            browserExe = FindEdgePath();

                        if (string.IsNullOrEmpty(browserExe))
                        {
                            // 找不到浏览器，回退到系统默认浏览器（无法支持app模式和profile）
                            LaunchWithSystemDefaultBrowser(item, forceNewWindow: !item.UseAppMode);
                            return;
                        }

                        string args = item.UseAppMode
                            ? $"--app={item.Target}"
                            : BuildNewWindowFlag(browserExe) + " " + (item.Target ?? "");
                        args += profileArgs;

                        LaunchBrowserAndTrack(item, browserExe, args);
                    }
                    else
                    {
                        // 普通模式：使用系统默认浏览器
                        if (!string.IsNullOrEmpty(browserExe))
                        {
                            // 用户指定了浏览器exe（非 App 模式必须加 --new-window）
                            LaunchBrowserAndTrack(item, browserExe, BuildNewWindowFlag(browserExe) + " " + (item.Target ?? ""));
                        }
                        else
                        {
                            // 使用系统默认浏览器（非 App 模式必须加 --new-window，需先解析出默认浏览器 exe）
                            LaunchWithSystemDefaultBrowser(item, forceNewWindow: true);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.failedToOpen", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string? FindEdgePath()
        {
            var paths = new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe")
            };
            return paths.FirstOrDefault(File.Exists);
        }

        /// <summary>非 App 模式强制新窗口打开 URL 的命令行标志：Chromium 系用 --new-window，Firefox 系用 -new-window</summary>
        private static string BuildNewWindowFlag(string? browserExePath)
        {
            if (!string.IsNullOrEmpty(browserExePath))
            {
                var name = Path.GetFileNameWithoutExtension(browserExePath).ToLowerInvariant();
                if (name == "firefox" || name == "waterfox" || name == "librewolf") return "-new-window";
            }
            return "--new-window";
        }

        /// <summary>使用系统默认浏览器打开 URL；forceNewWindow=true 时先解析默认浏览器 exe 再传 --new-window，解析失败才回退到 UseShellExecute。
        /// 同时后台轮询回填 item.WindowHandle，保证前台窗口高亮（黄色边框）在默认浏览器路径下也能生效。</summary>
        private void LaunchWithSystemDefaultBrowser(QuickItem item, bool forceNewWindow)
        {
            var url = item.Target ?? "";
            if (forceNewWindow)
            {
                var defaultExe = DataPollingService.FindDefaultBrowserExe();
                if (!string.IsNullOrEmpty(defaultExe) && File.Exists(defaultExe))
                {
                    LaunchBrowserAndTrack(item, defaultExe, BuildNewWindowFlag(defaultExe) + " " + url, useShellExecute: false);
                    return;
                }
            }
            // 解析失败兜底：UseShellExecute 无法传 --new-window 也拿不到具体浏览器 exe，无法跟踪窗口
            LogDebug($"open fallback shell-execute: item={item.Name} url={url}");
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        /// <summary>启动浏览器并后台追踪「启动后新增」的窗口句柄回填到 item.WindowHandle。
        /// 启动前先快照同进程已有窗口：轮询只认快照之外新出现的窗口，
        /// 避免新窗口创建延迟期间把用户自开的同浏览器窗口误绑定到本项（多开同浏览器场景的黄色边框错位根因）。</summary>
        private void LaunchBrowserAndTrack(QuickItem item, string exePath, string args, bool useShellExecute = true)
        {
            string pName = Path.GetFileNameWithoutExtension(exePath);
            var before = WindowFinder.SnapshotWindows(pName);
            LogDebug($"launch: item={item.Name} exe={exePath} args={args} preSnapshot={before.Count}");
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = useShellExecute
            };
            Process.Start(psi);

            Task.Run(async () =>
            {
                IntPtr foundHandle = IntPtr.Zero;
                int attempts = 0;
                while (foundHandle == IntPtr.Zero && attempts < 20)
                {
                    await Task.Delay(500);
                    attempts++;
                    foundHandle = WindowFinder.FindNewWindow(pName, _quickItemHandles, before);
                }
                LogDebug($"track: item={item.Name} attempts={attempts} handle=0x{foundHandle.ToInt64():X} title={GetWindowTitle(foundHandle)}");
                if (foundHandle != IntPtr.Zero)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        item.WindowHandle = foundHandle;
                        _quickItemHandles.Add(foundHandle);
                        ApplyTaskbarVisibility(item);
                        ApplyTopmostIfPossible(item);
                        try { RefreshActiveHighlight(); } catch { }
                    });
                    ScheduleHighlightRefresh();
                }
            });
        }

        /// <summary>诊断日志：写入 %LocalAppData%\SideDesk\Logs\quickitem-debug.log，用于排查前台高亮/窗口绑定问题</summary>
        private static void LogDebug(string message)
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "Logs");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "quickitem-debug.log"),
                    $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>取顶层窗口标题（诊断日志用，失败返回空串）</summary>
        private static string GetWindowTitle(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                int len = NativeMethods.GetWindowTextLength(hWnd);
                if (len <= 0) return "";
                var sb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                return sb.ToString();
            }
            catch { return ""; }
        }

        private bool TryActivateExistingWindow(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero) return false;
            var handle = item.WindowHandle;
            if (!NativeMethods.IsWindow(handle))
            {
                _quickItemHandles.Remove(handle);
                item.WindowHandle = IntPtr.Zero;
                return false;
            }
            try
            {
                bool iconic = NativeMethods.IsIconic(handle);
                if (iconic)
                    NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
                bool ok = NativeMethods.SetForegroundWindow(handle);
                ApplyTopmostIfPossible(item);
                LogDebug($"activate: item={item.Name} handle=0x{handle.ToInt64():X} iconic={iconic} setFg={ok} fgAfter=0x{NativeMethods.GetForegroundWindow().ToInt64():X}");
            }
            catch { }
            return true;
        }

        /// <summary>激活/启动后延迟补刷前台高亮：前台切换生效有延迟，且监视计时器可能已停，多档延迟确保黄框跟上</summary>
        private void ScheduleHighlightRefresh()
        {
            Task.Run(async () =>
            {
                foreach (var ms in new[] { 200, 600, 1200 })
                {
                    await Task.Delay(ms);
                    try { await _dispatcher.InvokeAsync(() => RefreshActiveHighlight()); }
                    catch { }
                }
            });
        }

        private void TrackProcessMainWindow(QuickItem item, Process proc)
        {
            Task.Run(async () =>
            {
                IntPtr handle = IntPtr.Zero;
                int attempts = 0;
                while (handle == IntPtr.Zero && attempts < 30)
                {
                    await Task.Delay(500);
                    attempts++;
                    try
                    {
                        if (proc.HasExited) break;
                        proc.Refresh();
                        if (proc.MainWindowHandle != IntPtr.Zero)
                            handle = proc.MainWindowHandle;
                    }
                    catch { break; }
                }
                if (handle != IntPtr.Zero)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        item.WindowHandle = handle;
                        _quickItemHandles.Add(handle);
                        ApplyTaskbarVisibility(item);
                        ApplyTopmostIfPossible(item);
                    });
                }
            });
        }

        private void CloseItemWindow(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero) return;
            var handle = item.WindowHandle;
            try
            {
                if (NativeMethods.IsWindow(handle))
                    NativeMethods.SendMessage(handle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
            _quickItemHandles.Remove(handle);
            item.WindowHandle = IntPtr.Zero;
        }

        private void ApplyTaskbarVisibility(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero || !NativeMethods.IsWindow(item.WindowHandle)) return;
            try
            {
                var taskbarList = (NativeMethods.ITaskbarList)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!)!;
                taskbarList.HrInit();
                if (item.ShowInTaskbar)
                    taskbarList.AddTab(item.WindowHandle);
                else
                    taskbarList.DeleteTab(item.WindowHandle);
                Marshal.ReleaseComObject(taskbarList);
            }
            catch { }
        }

        private void ApplyTopmostIfPossible(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero || !NativeMethods.IsWindow(item.WindowHandle)) return;
            try
            {
                IntPtr flag = item.AlwaysOnTop ? HWND_TOPMOST : HWND_NOTOPMOST;
                NativeMethods.SetWindowPos(item.WindowHandle, flag, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        #endregion



        #region Helpers

        /// <summary>大图标模式内容：桌面快捷方式风格，纯大图标在上 + 名称在下（居中、单行超长省略），无按钮背景。</summary>
        /// <summary>
        /// 快捷项名称文本：纯文本用原生 TextBlock——它按容器实际宽度（= 用户设置的侧栏/悬浮宽度）正确
        /// TextTrimming 截断（带省略号），宽度变化（收起 105 ↔ 悬浮展开）时自动重排（issue #42）。
        /// Emoji.Wpf.TextBlock 是自绘管线、不支持 TextTrimming：超宽文本被硬裁成「显示不全」且不随宽度
        /// 重排——仅当名称确实含 emoji（代理对）时才用它（保 emoji 渲染，牺牲 Trim）。
        /// 两种都挂 ToolTip：被截断时悬停可见全名。
        /// </summary>
        private System.Windows.Controls.TextBlock CreateNameTextBlock(string? name, bool center)
        {
            bool hasEmoji = (name ?? "").Any(char.IsHighSurrogate);
            System.Windows.Controls.TextBlock tb = hasEmoji
                ? new Emoji.Wpf.TextBlock { Text = name ?? "" }
                : new System.Windows.Controls.TextBlock { Text = name ?? "", TextTrimming = TextTrimming.CharacterEllipsis };
            tb.FontSize = 11;
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.ToolTip = name;
            if (center)
            {
                tb.HorizontalAlignment = HorizontalAlignment.Stretch;
                tb.TextAlignment = TextAlignment.Center;
            }
            return tb;
        }

        private object BuildLargeIconContent(QuickItem item)
        {
            BitmapSource? imgIcon = null;
            string? emojiIcon = null;
            if (!string.IsNullOrEmpty(item.Icon))
            {
                if (FaviconService.IsPathIcon(item.Icon))
                    imgIcon = FaviconService.LoadFileIcon(item.Icon);
                else
                    emojiIcon = item.Icon;
            }
            // 程序/窗口类项未设图标时，自动从 Target 提取应用图标
            if (imgIcon == null && emojiIcon == null && item.Type == "program")
                imgIcon = FaviconService.LoadFileIcon(item.Target);

            var panel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Stretch };

            // 图标尺寸随列宽动态计算：大图标占满单元格宽度（预留左右内边距，上限 40x40），高度=宽度保持 1:1，
            // 避免固定尺寸与列数不匹配导致图标变形/裁边
            FrameworkElement iconEl;
            if (emojiIcon != null)
                iconEl = new Emoji.Wpf.TextBlock { Text = emojiIcon, FontSize = 34 };
            else if (imgIcon != null)
            {
                // 单个 Rectangle 自定尺寸（无子元素测量干扰，不会被图片原始像素撑大），
                // DrawingBrush 在 1:1 区域内等比居中绘制图标
                if (imgIcon.CanFreeze) imgIcon.Freeze();
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Fill = new System.Windows.Media.DrawingBrush
                    {
                        Drawing = new System.Windows.Media.ImageDrawing(imgIcon, new Rect(0, 0, 1, 1)),
                        Stretch = System.Windows.Media.Stretch.Uniform
                    },
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                // 布局就绪后：宽 = min(单元格宽 - 边距, 40)，高 = 宽（1:1）
                rect.Loaded += (s, e) =>
                {
                    rect.SetBinding(FrameworkElement.WidthProperty,
                        new System.Windows.Data.Binding("ActualWidth") { Source = panel, Converter = new SubtractConverter(6) });
                    rect.SetBinding(FrameworkElement.HeightProperty,
                        new System.Windows.Data.Binding("ActualWidth") { Source = rect });
                };
                iconEl = rect;
            }
            else
            {
                // 无图标：放一个与真实图标同尺寸的空白占位框（同样 min(单元格宽-6,40) 正方形绑定），
                // 既作“空的默认图标”占位，又保证按钮高度与相邻有图标项一致、不塌下去
                var placeholder = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderBrush = (Brush)Application.Current.FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    Background = (Brush)Application.Current.FindResource("BrushInputBG"),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                placeholder.Loaded += (s, e) =>
                {
                    placeholder.SetBinding(FrameworkElement.WidthProperty,
                        new System.Windows.Data.Binding("ActualWidth") { Source = panel, Converter = new SubtractConverter(6) });
                    placeholder.SetBinding(FrameworkElement.HeightProperty,
                        new System.Windows.Data.Binding("ActualWidth") { Source = placeholder });
                };
                iconEl = placeholder;
            }
            iconEl.HorizontalAlignment = HorizontalAlignment.Center;
            iconEl.Margin = new Thickness(0, 0, 0, 4);
            panel.Children.Add(iconEl);

            panel.Children.Add(CreateNameTextBlock(item.Name, center: true));

            return panel;
        }

        /// <summary>
        /// 程序图标自愈：并发提取风暴下单次提取可能瞬时失败（返回 null）。
        /// 后台延时重试提取（风暴过后即可成功），一旦拿到图标就回 UI 线程重建按钮内容，
        /// 无需重启即可显示。LoadFileIcon 不缓存 null，每次重试都是全新提取。
        /// </summary>
        private void HealProgramIconAsync(Button btn, QuickItem item, string iconPath, bool largeIcon)
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                BitmapSource? src = null;
                for (int attempt = 0; attempt < 6 && src == null; attempt++)
                {
                    await System.Threading.Tasks.Task.Delay(300);
                    src = FaviconService.LoadFileIcon(iconPath);
                }
                if (src == null) return;
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    btn.Content = largeIcon
                        ? BuildLargeIconContent(item)
                        : BuildItemContent(item, HorizontalAlignment.Left);
                });
            });
        }

        /// <summary>
        /// 网址项图标自愈：缓存的 favicon 本地文件丢失（清缓存/换机/云端同步下来但文件不在本机）
        /// 或添加时从未抓到时图标为空。后台按网址重新抓取 favicon（节流+失败负缓存），
        /// 成功后回填 item.Icon 并持久化、预加载进内存缓存、刷新按钮内容，无需重启或重新添加。
        /// </summary>
        private void HealUrlIconAsync(Button btn, QuickItem item, bool largeIcon)
        {
            var url = item.Target;
            System.Threading.Tasks.Task.Run(async () =>
            {
                string? path = null;
                try { path = await FaviconService.FetchFaviconThrottledAsync(url); } catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", "heal fetch threw: " + ex.Message); }
                Framework.RuntimeLog.Debug("Favicon", $"heal {url} -> {(path ?? "<null>")}");
                if (string.IsNullOrEmpty(path)) return;
                // 预加载进内存缓存，确保回填后按钮重建必命中，不会再次空白
                var src = FaviconService.LoadFileIcon(path);
                if (src == null) return;
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    item.Icon = path;         // 回填新的本地缓存路径
                    QuickGroupManager.Save(); // 持久化，避免每次渲染都重抓
                    btn.Content = largeIcon
                        ? BuildLargeIconContent(item)
                        : BuildItemContent(item, HorizontalAlignment.Left);
                });
            });
        }

        /// <summary>构建按钮内容（图标 + 名称）。图标优先级：emoji 字符 > 路径图标 > 程序项自动从 Target 提取。</summary>
        private object BuildItemContent(QuickItem item, HorizontalAlignment align = HorizontalAlignment.Center)
        {
            BitmapSource? imgIcon = null;
            string? emojiIcon = null;
            if (!string.IsNullOrEmpty(item.Icon))
            {
                if (FaviconService.IsPathIcon(item.Icon))
                    imgIcon = FaviconService.LoadFileIcon(item.Icon);   // 路径图标
                else
                    emojiIcon = item.Icon;              // emoji 图标
            }
            // 程序/窗口类项未设图标时，自动从 Target 提取应用图标
            if (imgIcon == null && emojiIcon == null && item.Type == "program")
                imgIcon = FaviconService.LoadFileIcon(item.Target);

            var nameTb = CreateNameTextBlock(item.Name, center: false);

            if (emojiIcon != null)
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align };
                panel.Children.Add(new Emoji.Wpf.TextBlock { Text = emojiIcon, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                panel.Children.Add(nameTb);
                return panel;
            }
            if (imgIcon != null)
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align };
                panel.Children.Add(new Image { Source = imgIcon, Width = 14, Height = 14, Stretch = System.Windows.Media.Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                panel.Children.Add(nameTb);
                return panel;
            }
            return nameTb;
        }

        /// <summary>减法转换器：值 - offset，上限 40（大图标宽度 = min(单元格宽 - 边距, 40)）</summary>
        private sealed class SubtractConverter : System.Windows.Data.IValueConverter
        {
            private readonly double _offset;
            public SubtractConverter(double offset) { _offset = offset; }
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
                => value is double d ? Math.Min(40.0, Math.Max(0, d - _offset)) : 0.0;
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
                => throw new NotSupportedException();
        }

        /// <summary>构建图标预览元素：路径显示提取的图标，其余显示 emoji 文本。</summary>
        internal static FrameworkElement BuildIconPreview(string text)
        {
            if (FaviconService.IsPathIcon(text))
            {
                var src = FaviconService.LoadFileIcon(text);
                if (src != null)
                    return new Image { Source = src, Width = 20, Height = 20, Stretch = System.Windows.Media.Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
                return new TextBlock { Text = "?", FontSize = 14, Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center };
            }
            return new Emoji.Wpf.TextBlock { Text = text, FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        }

        private class ItemButtonRef
        {
            public QuickItem Item = null!;
            public Button Button = null!;
            public Brush BaseBackground = Brushes.Transparent;
            public bool IsActive;
            public bool IsAlive;
        }

        #endregion
    }
}
