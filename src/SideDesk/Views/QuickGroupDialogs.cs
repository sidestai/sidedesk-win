using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SideDesk.Windows;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.Views;

/// <summary>
/// 快捷组对话框群对宿主的依赖（#90 批 1：从 QuickGroupUIService.Dialogs region 迁出）。
/// 只声明真正用到的 5 个成员——把原先"对话框方法直取 Service 私有状态"的隐式耦合变成显式契约，
/// 这也是这批整改的目的：UI 归 UI，服务归服务，中间靠窄接口说话。
/// </summary>
internal interface IQuickGroupDialogHost
{
    Window? OwnerWindow { get; }
    WindowConfig? OwnerWindowConfig { get; }
    void LoadGroups();
    void RefreshGroupView();
    void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel);
    void AddGroupToUI(QuickGroup group);
    object BuildItemContent(QuickItem item, HorizontalAlignment align);
    /// <summary>登记一个归属快捷组项的窗口句柄（选窗口对话框用；避免暴露服务的可变集合）</summary>
    void TrackWindowHandle(IntPtr hwnd);
}

/// <summary>
/// 快捷组对话框群（原先塞在 QuickGroupUIService 的 Dialogs region 里，974 行）：
/// 新增项 / 程序选择 / 编辑项 / 选窗口 四类弹窗。搬出来之后 Service 不再直接 new Window。
/// 拆两个分片文件是因为门禁要求单文件 ≤800 行（新文件上限）。
/// </summary>
internal sealed partial class QuickGroupDialogs
{
    private readonly IQuickGroupDialogHost _host;

    public QuickGroupDialogs(IQuickGroupDialogHost host) => _host = host;

    // ---- 与宿主同名转发：搬过来的方法体因此零改动（也把依赖收在一处，便于日后继续下沉）----
    private Window? OwnerWindow => _host.OwnerWindow;     private WindowConfig? OwnerWindowConfig => _host.OwnerWindowConfig;
    private void LoadGroups() => _host.LoadGroups();     private void RefreshGroupView() => _host.RefreshGroupView();
    private void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel) => _host.AddNewItemToUI(newItem, groupId, contentPanel);
    private void AddGroupToUI(QuickGroup group) => _host.AddGroupToUI(group);     private static FrameworkElement BuildIconPreview(string text) => QuickGroupWidgetBuilder.BuildIconPreview(text);
    private object BuildItemContent(QuickItem item, HorizontalAlignment align = HorizontalAlignment.Center) => _host.BuildItemContent(item, align);
        public void AddItemToDefaultGroup(string presetType)
        {
            string groupId = Composition.AppContainer.Resolve<QuickGroupService>().GetOrCreateDefaultGroup();
            ShowAddItemDialog(groupId, null, presetType);
        }

        public void ShowAddItemDialog(string groupId, UniformGrid? contentPanel, string? presetType)
        {
            if (presetType == "advanced")
            {
                // 使用扩展编辑窗口（简单模式 + 高级 JSON）
                var editor = new ExtensionEditorWindow(null, groupId);
                editor.Owner = OwnerWindow;
                if (editor.ShowDialog() == true && editor.Result != null)
                {
                    Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, editor.Result);
                    Composition.AppContainer.Resolve<QuickGroupService>().Save();
                    AddNewItemToUI(editor.Result, groupId, contentPanel);
                }
                return;
            }

            if (presetType == "url")
            {
                // 使用 AddShortcutDialog（支持批量模式）——构造与模态收口到 DialogService（首个真实调用点）
                var (shortcutResult, shortcutDialog) = Composition.AppContainer.Resolve<Services.UI.DialogService>().ShowDialog<AddShortcutDialog>(d => d.Owner = OwnerWindow);
                if (shortcutResult == true)
                {
                    if (shortcutDialog.BatchResults != null && shortcutDialog.BatchResults.Count > 0)
                    {
                        foreach (var result in shortcutDialog.BatchResults)
                        {
                            var newItem = new QuickItem
                            {
                                Name = string.IsNullOrEmpty(result.Name)
                                    ? (string.IsNullOrEmpty(result.Url) ? Framework.Lang.T("nativePanel.newShortcutItem") : result.Url)
                                    : result.Name,
                                Icon = result.Icon,
                                Type = "url",
                                Target = result.Url,
                                UseAppMode = result.IsAppMode,
                                UseBuiltinBrowser = result.UseBuiltinBrowser,
                                BrowserId = result.BrowserId,
                                ProfileId = result.ProfileId
                            };
                            Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, newItem);
                        }
                        Composition.AppContainer.Resolve<QuickGroupService>().Save();
                        RefreshGroupView();
                    }
                    else if (shortcutDialog.SingleResult != null)
                    {
                        var result = shortcutDialog.SingleResult;
                        var newItem = new QuickItem
                        {
                            Name = string.IsNullOrEmpty(result.Name)
                                ? (string.IsNullOrEmpty(result.Url) ? Framework.Lang.T("nativePanel.newShortcutItem") : result.Url)
                                : result.Name,
                            Icon = result.Icon,
                            Type = "url",
                            Target = result.Url,
                            UseAppMode = result.IsAppMode,
                            UseBuiltinBrowser = result.UseBuiltinBrowser,
                            BrowserId = result.BrowserId,
                            ProfileId = result.ProfileId,
                            BackgroundColor = result.BackgroundColor
                        };
                        Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, newItem);
                        Composition.AppContainer.Resolve<QuickGroupService>().Save();
                        AddNewItemToUI(newItem, groupId, contentPanel);
                    }
                }
                return;
            }

            // 程序类型：Tab式对话框
            var dialog = new Window
            {
                Title = Framework.Lang.T("settings.addProgram"),
                Width = 460,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Owner = OwnerWindow
            };
            dialog.SourceInitialized += (s, ev) => App.UpdateWindowDwmTheme(dialog);

            var app = (App)Application.Current;
            var rootPanel = new StackPanel { Margin = new Thickness(20) };

            // 标题
            rootPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.addProgram"),
                FontWeight = FontWeights.Bold,
                FontSize = (double)Application.Current.FindResource("FontSizeSubtitle"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Margin = new Thickness(0, 0, 0, 16)
            });

            // === Tab 按钮栏 ===
            var tabBar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };

            // 应用市场入口（右侧）
            var marketBtn = new Button
            {
                Content = Framework.Lang.T("nativePanel.appMarket"),
                Padding = new Thickness(12, 6, 12, 6),
                Style = (Style)Application.Current.FindResource("GhostButtonStyle")
            };
            marketBtn.Click += (s, ev2) => MarketWindow.Open("/app-market", Framework.Lang.T("nativePanel.appMarket"));
            DockPanel.SetDock(marketBtn, Dock.Right);
            tabBar.Children.Add(marketBtn);

            var tabStack = new StackPanel { Orientation = Orientation.Horizontal };
            var tabManual = new Button { Content = Framework.Lang.T("nativePanel.typeManually"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0) };
            var tabList = new Button { Content = Framework.Lang.T("nativePanel.fromList"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0) };
            var tabBrowser = new Button { Content = Framework.Lang.T("common.browser"), Padding = new Thickness(12, 6, 12, 6) };
            tabStack.Children.Add(tabManual);
            tabStack.Children.Add(tabList);
            tabStack.Children.Add(tabBrowser);
            tabBar.Children.Add(tabStack);
            rootPanel.Children.Add(tabBar);

            // === Tab 内容容器 ===
            var tabContentArea = new Border
            {
                MinHeight = 60,
                Margin = new Thickness(0, 0, 0, 12),
                Background = (Brush)Application.Current.FindResource("BrushInputBG"),
                BorderBrush = (Brush)Application.Current.FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12)
            };
            rootPanel.Children.Add(tabContentArea);

            // Tab 1 内容：自行输入
            var manualPanel = new StackPanel();
            var browseBtn = new Button
            {
                Content = Framework.Lang.T("nativePanel.browseForExe"),
                Style = (Style)Application.Current.FindResource("GhostButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 6, 12, 6)
            };
            manualPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.clickTheButtonBelow"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            });
            manualPanel.Children.Add(browseBtn);

            // Tab 2 内容：从列表选择（已注册程序 / 已安装应用两个入口，点击弹出对应列表，选中后自动填充名称与路径）
            var listPanel = new StackPanel();
            var pickRegisteredBtn = new Button
            {
                Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.pickFromRegisteredPrograms") },
                Style = (Style)Application.Current.FindResource("GhostButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 0)
            };
            var pickInstalledBtn = new Button
            {
                Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.pickFromInstalledApps") },
                Style = (Style)Application.Current.FindResource("GhostButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 6, 12, 6)
            };
            var pickBtnRow = new StackPanel { Orientation = Orientation.Horizontal };
            pickBtnRow.Children.Add(pickRegisteredBtn);
            pickBtnRow.Children.Add(pickInstalledBtn);
            listPanel.Children.Add(pickBtnRow);

            // Tab 3 内容：浏览器选择
            var browserPanel = new StackPanel();
            ComboBox? profileCombo = null;
            if (app.ProgramRegistry.Browsers.Count == 0)
            {
                browserPanel.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noConfiguredBrowsersPlease"),
                    Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                    FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var browserListBox = new ListBox
                {
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    MaxHeight = 150,
                    Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                    ItemContainerStyle = (Style)Application.Current.FindResource("GlobalListBoxItemStyle")
                };
                ScrollViewer.SetHorizontalScrollBarVisibility(browserListBox, ScrollBarVisibility.Disabled);
                foreach (var browser in app.ProgramRegistry.Browsers)
                {
                    var itemPanel = new StackPanel();
                    itemPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = browser.Name,
                        Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                        FontSize = (double)Application.Current.FindResource("FontSizeNormal")
                    });
                    itemPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = browser.ExePath,
                        Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                        FontSize = (double)Application.Current.FindResource("FontSizeTiny"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    browserListBox.Items.Add(itemPanel);
                }
                browserPanel.Children.Add(browserListBox);

                // Profile 选择（默认隐藏，选中有 Profile 的浏览器后才显示）
                profileCombo = new ComboBox
                {
                    Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle"),
                    Margin = new Thickness(0, 8, 0, 0),
                    Visibility = Visibility.Collapsed
                };
                browserPanel.Children.Add(profileCombo);
            }

            // 默认显示 Tab 1
            tabContentArea.Child = manualPanel;

            // === 通用区域 ===
            // 名称
            var nameDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var nameLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.nameLabel"), Width = 60, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("BrushTextMain") };
            DockPanel.SetDock(nameLabel, Dock.Left);
            nameDock.Children.Add(nameLabel);
            var nameBox = new TextBox { Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            nameDock.Children.Add(nameBox);
            rootPanel.Children.Add(nameDock);

            // 图标（与编辑对话框一致：支持 emoji 字符或文件路径，如 exe 自动提取程序图标）
            var iconDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var iconLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.iconLabel"), Width = 60, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("BrushTextMain") };
            DockPanel.SetDock(iconLabel, Dock.Left);
            iconDock.Children.Add(iconLabel);
            var iconPreviewHost = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Content = BuildIconPreview("") };
            DockPanel.SetDock(iconPreviewHost, Dock.Right);
            iconDock.Children.Add(iconPreviewHost);
            var iconBox = new TextBox { Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle"), ToolTip = Framework.Lang.T("common.iconLabel") };
            iconBox.TextChanged += (s, ev2) => iconPreviewHost.Content = BuildIconPreview(iconBox.Text.Trim());
            iconDock.Children.Add(iconBox);
            rootPanel.Children.Add(iconDock);

            // 路径
            var targetDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var targetLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.path"), Width = 60, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("BrushTextMain") };
            DockPanel.SetDock(targetLabel, Dock.Left);
            targetDock.Children.Add(targetLabel);
            var targetBox = new TextBox { Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            targetDock.Children.Add(targetBox);
            rootPanel.Children.Add(targetDock);

            // 启动命令行
            var argsDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var argsLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.commandLine"), Width = 60, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("BrushTextMain") };
            DockPanel.SetDock(argsLabel, Dock.Left);
            argsDock.Children.Add(argsLabel);
            var argsBox = new TextBox { Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            argsDock.Children.Add(argsBox);
            rootPanel.Children.Add(argsDock);

            // === 背景颜色选择 ===
            var colorLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("shortcut.buttonColorLabel"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                FontSize = (double)Application.Current.FindResource("FontSizeNormal"),
                Margin = new Thickness(0, 4, 0, 8)
            };
            rootPanel.Children.Add(colorLabel);

            var presetColors = new[]
            {
                "#3498DB", "#2ECC71", "#E74C3C", "#9B59B6",
                "#F39C12", "#1ABC9C", "#E67E22", "#34495E",
                "#2980B9", "#27AE60", "#C0392B", "#8E44AD"
            };
            // null = 默认透明背景（首个透明色块可选，也可手动点其它颜色）
            string? selectedColor = null;

            var colorPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            Border? selectedColorBorder = null;

            // 透明选项（默认选中）：留空 BackgroundColor，按钮不填充背景色
            var transparentSwatch = new Border
            {
                Width = 32, Height = 32,
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                BorderBrush = (Brush)Application.Current.FindResource("BrushAccent"),
                BorderThickness = new Thickness(2),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = null,
                ToolTip = Framework.Lang.T("common.none")
            };
            // 斜线标识“无颜色”（透明背景在浅色面板上不可见）
            transparentSwatch.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 3,29 L 29,3"),
                Stroke = (Brush)Application.Current.FindResource("BrushTextMuted"),
                StrokeThickness = 2,
                Stretch = System.Windows.Media.Stretch.Fill
            };
            selectedColorBorder = transparentSwatch;
            transparentSwatch.MouseLeftButtonUp += (s, ev2) =>
            {
                selectedColor = null;
                foreach (UIElement child in colorPanel.Children)
                {
                    if (child is Border b) b.BorderBrush = Brushes.Transparent;
                }
                transparentSwatch.BorderBrush = (Brush)Application.Current.FindResource("BrushAccent");
                selectedColorBorder = transparentSwatch;
            };
            colorPanel.Children.Add(transparentSwatch);

            foreach (var color in presetColors)
            {
                var swatch = new Border
                {
                    Width = 32, Height = 32,
                    Margin = new Thickness(0, 0, 8, 8),
                    CornerRadius = new CornerRadius(6),
                    Background = (SolidColorBrush)new BrushConverter().ConvertFrom(color)!,
                    BorderBrush = color == selectedColor ? (Brush)Application.Current.FindResource("BrushAccent") : Brushes.Transparent,
                    BorderThickness = new Thickness(2),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Tag = color
                };
                if (color == selectedColor) selectedColorBorder = swatch;

                swatch.MouseLeftButtonUp += (s, ev2) =>
                {
                    selectedColor = (string)swatch.Tag!;
                    // 清除所有边框
                    foreach (UIElement child in colorPanel.Children)
                    {
                        if (child is Border b) b.BorderBrush = Brushes.Transparent;
                    }
                    swatch.BorderBrush = (Brush)Application.Current.FindResource("BrushAccent");
                    selectedColorBorder = swatch;
                };
                colorPanel.Children.Add(swatch);
            }
            rootPanel.Children.Add(colorPanel);

            // === Tab 切换逻辑 ===
            Action<int> switchTab = (int tabIndex) =>
            {
                tabManual.Style = tabIndex == 0 ? (Style)Application.Current.FindResource("PrimaryButtonStyle") : (Style)Application.Current.FindResource("GhostButtonStyle");
                tabList.Style = tabIndex == 1 ? (Style)Application.Current.FindResource("PrimaryButtonStyle") : (Style)Application.Current.FindResource("GhostButtonStyle");
                tabBrowser.Style = tabIndex == 2 ? (Style)Application.Current.FindResource("PrimaryButtonStyle") : (Style)Application.Current.FindResource("GhostButtonStyle");

                switch (tabIndex)
                {
                    case 0: tabContentArea.Child = manualPanel; break;
                    case 1: tabContentArea.Child = listPanel; break;
                    case 2: tabContentArea.Child = browserPanel; break;
                }
            };
            // 默认选中第一个
            switchTab(0);

            tabManual.Click += (s, ev2) => switchTab(0);
            tabList.Click += (s, ev2) => switchTab(1);
            tabBrowser.Click += (s, ev2) => switchTab(2);

            // === 浏览按钮事件 ===
            browseBtn.Click += (s, ev2) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = Framework.Lang.T("settings.exeFilter"),
                    Title = Framework.Lang.T("settings.selectProgram")
                };
                if (dlg.ShowDialog() == true)
                {
                    targetBox.Text = dlg.FileName;
                    // exe 自带图标：选完程序后图标框为空时自动带入其路径（渲染时提取程序图标）
                    if (string.IsNullOrWhiteSpace(iconBox.Text))
                        iconBox.Text = dlg.FileName;
                    if (string.IsNullOrEmpty(nameBox.Text))
                        nameBox.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
                }
            };

            // === 列表选择事件（弹出已注册程序 / 已安装应用列表，选中后填充名称与路径） ===
            pickRegisteredBtn.Click += (s, ev2) =>
            {
                if (app.ProgramRegistry.Programs.Count == 0)
                {
                    ThemedMessageBox.Show(OwnerWindow, Framework.Lang.T("nativePanel.noRegisteredProgramsPlease"));
                    return;
                }
                var entries = app.ProgramRegistry.Programs.Select(p => new ProgramPickerEntry
                {
                    Name = p.Name, Sub = p.ExePath, IconPath = p.ExePath, FillName = p.Name, FillPath = p.ExePath
                }).ToList();
                var sel = ShowProgramPickerDialog(Framework.Lang.T("settings.registeredPrograms"), entries);
                // exe 自带图标：选中程序后图标框为空时自动带入其路径（渲染时提取程序图标）
                if (sel != null) { nameBox.Text = sel.FillName ?? ""; targetBox.Text = sel.FillPath ?? ""; if (string.IsNullOrWhiteSpace(iconBox.Text)) iconBox.Text = sel.FillPath ?? ""; }
            };
            pickInstalledBtn.Click += (s, ev2) =>
            {
                Action openPicker = () =>
                {
                    var entries = InstalledAppsService.GetCached()
                        .Select(a => new ProgramPickerEntry
                        {
                            Name = a.Name,
                            Sub = string.Join("  ", new[] { a.Version, a.Publisher }.Where(x => !string.IsNullOrWhiteSpace(x))),
                            IconPath = a.IconPath,
                            FillName = a.Name,
                            FillPath = a.LaunchExe
                        })
                        .Where(e => e.FillPath != null)
                        .ToList();
                    var sel = ShowProgramPickerDialog(Framework.Lang.T("settings.installedApps"), entries);
                    // exe 自带图标：选中程序后图标框为空时自动带入其路径（渲染时提取程序图标）
                    if (sel != null) { nameBox.Text = sel.FillName ?? ""; targetBox.Text = sel.FillPath ?? ""; if (string.IsNullOrWhiteSpace(iconBox.Text)) iconBox.Text = sel.FillPath ?? ""; }
                };
                if (InstalledAppsService.GetCached().Count > 0) openPicker();
                else InstalledAppsService.EnsureLoaded(_ => Application.Current.Dispatcher.BeginInvoke(openPicker));
            };

            // === 浏览器选择事件 ===
            string? selectedBrowserId = null;
            string? selectedProfileId = null;
            if (app.ProgramRegistry.Browsers.Count > 0)
            {
                var browserListBox = browserPanel.Children[0] as ListBox;
                if (browserListBox != null)
                {
                    browserListBox.SelectionChanged += (s, ev2) =>
                    {
                        if (browserListBox.SelectedIndex < 0) return;
                        var browser = app.ProgramRegistry.Browsers[browserListBox.SelectedIndex];
                        nameBox.Text = browser.Name;
                        targetBox.Text = browser.ExePath;
                        selectedBrowserId = browser.Id;
                        selectedProfileId = null;

                        // 显示 Profile
                        if (profileCombo != null)
                        {
                            profileCombo.Items.Clear();
                            if (browser.Profiles.Count > 0)
                            {
                                profileCombo.Items.Add(Framework.Lang.T("common.none"));
                                foreach (var p in browser.Profiles)
                                    profileCombo.Items.Add(p.Name);
                                profileCombo.SelectedIndex = 0;
                                profileCombo.Visibility = Visibility.Visible;
                            }
                            else
                            {
                                profileCombo.Visibility = Visibility.Collapsed;
                            }
                        }
                    };
                }
                if (profileCombo != null)
                {
                    profileCombo.SelectionChanged += (s, ev2) =>
                    {
                        if (profileCombo.SelectedIndex <= 0) { selectedProfileId = null; return; }
                        var browserListBox2 = browserPanel.Children[0] as ListBox;
                        if (browserListBox2?.SelectedIndex >= 0)
                        {
                            var browser = app.ProgramRegistry.Browsers[browserListBox2.SelectedIndex];
                            int pIdx = profileCombo.SelectedIndex - 1;
                            if (pIdx >= 0 && pIdx < browser.Profiles.Count)
                                selectedProfileId = browser.Profiles[pIdx].Id;
                        }
                    };
                }
            }

            // === 按钮 ===
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, ev2) =>
            {
                string name = nameBox.Text.Trim();
                string target = targetBox.Text.Trim();
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(target)) { ThemedMessageBox.Show(OwnerWindow, Framework.Lang.T("nativePanel.pleaseFillInThe")); return; }
                var newItem = new QuickItem
                {
                    Name = name,
                    Icon = string.IsNullOrEmpty(iconBox.Text.Trim()) ? null : iconBox.Text.Trim(),
                    Type = "program",
                    Target = target,
                    UseAppMode = false,
                    LaunchArgs = argsBox.Text.Trim(),
                    BrowserId = selectedBrowserId,
                    ProfileId = selectedProfileId,
                    BackgroundColor = selectedColor
                };
                Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, newItem);
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                AddNewItemToUI(newItem, groupId, contentPanel);
                dialog.Close();
            };
            cancelBtn.Click += (s, ev2) => dialog.Close();
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            rootPanel.Children.Add(btnPanel);

            dialog.Content = rootPanel;
            dialog.ShowDialog();
        }

}
