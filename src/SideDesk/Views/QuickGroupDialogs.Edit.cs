
using SideDesk.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Windows.Input;
using SideDesk.Controls;
using SideDesk.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.Views;

/// <summary>QuickGroupDialogs 第二分片：程序选择 / 编辑项 / 选窗口（门禁单文件上限所迫，非功能切分）。</summary>
internal sealed partial class QuickGroupDialogs
{
        /// <summary>程序选择弹窗条目（显示名/辅助文本/图标来源/点击后回填值）。</summary>
        internal sealed class ProgramPickerEntry
        {
            public string Name = "";
            public string Sub = "";
            public string? IconPath;
            public string? FillName;
            public string? FillPath;
        }

        /// <summary>弹出程序选择对话框（带搜索）；点击条目返回并关闭，未选择返回 null。</summary>
        public ProgramPickerEntry? ShowProgramPickerDialog(string title, List<ProgramPickerEntry> entries)
        {
            ProgramPickerEntry? selected = null;
            var win = new Window
            {
                Title = title,
                Width = 440, Height = 560,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = OwnerWindow,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG")
            };
            win.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(win);

            var root = new DockPanel { Margin = new Thickness(12) };
            var searchBox = new TextBox
            {
                Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle"),
                ToolTip = Framework.Lang.T("common.search"),
                Margin = new Thickness(0, 0, 0, 8)
            };
            DockPanel.SetDock(searchBox, Dock.Top);
            root.Children.Add(searchBox);

            var list = new StackPanel();
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });

            Action rebuild = () =>
            {
                list.Children.Clear();
                var filter = searchBox.Text.Trim();
                var shown = entries.Where(e =>
                    string.IsNullOrEmpty(filter) ||
                    e.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    e.Sub.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (shown.Count == 0)
                {
                    list.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = Framework.Lang.T("nativePanel.noMatchingResults"),
                        Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                        FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                        Margin = new Thickness(8)
                    });
                    return;
                }
                foreach (var e in shown)
                {
                    var row = new Border
                    {
                        Padding = new Thickness(6, 5, 6, 5),
                        CornerRadius = new CornerRadius(4),
                        Cursor = Cursors.Hand
                    };
                    var dock = new DockPanel();
                    var iconBox = new Image
                    {
                        Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    DockPanel.SetDock(iconBox, Dock.Left);
                    dock.Children.Add(iconBox);
                    var info = new StackPanel();
                    info.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = e.Name,
                        Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                        FontSize = (double)Application.Current.FindResource("FontSizeNormal"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    if (!string.IsNullOrWhiteSpace(e.Sub))
                        info.Children.Add(new Emoji.Wpf.TextBlock
                        {
                            Text = e.Sub,
                            Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                            FontSize = (double)Application.Current.FindResource("FontSizeTiny"),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                    dock.Children.Add(info);
                    row.Child = dock;
                    row.MouseLeftButtonUp += (s, ev) =>
                    {
                        selected = e;
                        // 选中即同步预热图标缓存：保证“弹窗里看得到的图标，关闭后主界面渲染新项必命中缓存”，
                        // 杜绝“添加后主界面图标空白、重启才恢复”（单发提取，后台风暴已被限流消除，不会阻塞）
                        var warmPath = e.FillPath ?? e.IconPath;
                        if (!string.IsNullOrEmpty(warmPath)) FaviconService.LoadFileIcon(warmPath);
                        win.DialogResult = true;
                        win.Close();
                    };
                    row.MouseEnter += (s, ev) => row.Background = (Brush)Application.Current.FindResource("BrushInputBG");
                    row.MouseLeave += (s, ev) => row.Background = Brushes.Transparent;
                    list.Children.Add(row);

                    var iconPath = e.IconPath;
                    if (!string.IsNullOrEmpty(iconPath))
                    {
                        // 节流加载：避免对上百程序无上限并发提图标（搜索重建会反复触发）引发 ExtractAssociatedIcon 瞬时失败风暴
                        var box = iconBox;
                        _ = FaviconService.LoadFileIconThrottledAsync(iconPath).ContinueWith(t =>
                        {
                            if (t.Result != null) UiDispatch.Post(() => box.Source = t.Result);
                        });
                    }
                }
            };
            searchBox.TextChanged += (s, e) => rebuild();
            rebuild();

            win.Content = root;
            return win.ShowDialog() == true ? selected : null;
        }

        public void ShowEditItemDialog(QuickItem item, string groupId, Button itemBtn)
        {
            // 高级项：用扩展编辑窗口编辑（回填已有 JSON 配置）
            if (item.Type == "advanced")
            {
                var editor = new ExtensionEditorWindow(item, groupId);
                editor.Owner = OwnerWindow;
                if (editor.ShowDialog() == true)
                {
                    Composition.AppContainer.Resolve<QuickGroupService>().Save();
                    RefreshGroupView();
                }
                return;
            }

            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editItem"), Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Owner = OwnerWindow
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var rootPanel = new StackPanel { Margin = new Thickness(20) };

            // 名称
            rootPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.name"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var nameBox = new EmojiTextBox { Text = item.Name };
            rootPanel.Children.Add(nameBox);

            // 图标（支持 emoji 字符 或 文件路径；程序类项默认预填当前图标来源路径，可编辑）
            string iconInitial = !string.IsNullOrEmpty(item.Icon) ? item.Icon : (item.Type == "program" ? item.Target : "");
            var iconDock = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var iconLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.iconLabel"), Width = 50, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.FindResource("BrushTextMain") };
            DockPanel.SetDock(iconLabel, Dock.Left);
            iconDock.Children.Add(iconLabel);
            var iconPreviewHost = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Content = BuildIconPreview(iconInitial) };
            DockPanel.SetDock(iconPreviewHost, Dock.Right);
            iconDock.Children.Add(iconPreviewHost);
            var iconBox = new TextBox { Text = iconInitial, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            iconBox.TextChanged += (s, ev) => iconPreviewHost.Content = BuildIconPreview(iconBox.Text.Trim());
            iconDock.Children.Add(iconBox);
            rootPanel.Children.Add(iconDock);

            // 目标
            rootPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.target"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 12, 0, 6)
            });
            var targetBox = new TextBox
            {
                Text = item.Target,
                Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle")
            };
            rootPanel.Children.Add(targetBox);

            // App 模式开关
            var appModePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var appModeSwitch = new CheckBox
            {
                IsChecked = item.UseAppMode,
                Style = (Style)Application.Current.FindResource("RaycastSwitchStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var appModeLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.appMode"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            appModePanel.Children.Add(appModeSwitch);
            appModePanel.Children.Add(appModeLabel);
            rootPanel.Children.Add(appModePanel);

            // 内置浏览器打开开关（#57）：WebView2 弹窗 + 页内悬浮分享按钮
            var builtinPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0)
            };
            var builtinSwitch = new CheckBox
            {
                IsChecked = item.UseBuiltinBrowser,
                Style = (Style)Application.Current.FindResource("RaycastSwitchStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var builtinLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("webpopup.openBuiltin"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            builtinPanel.Children.Add(builtinSwitch);
            builtinPanel.Children.Add(builtinLabel);
            rootPanel.Children.Add(builtinPanel);

            // 按钮颜色
            rootPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("shortcut.buttonColor"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmall"),
                Margin = new Thickness(0, 14, 0, 6)
            });
            var colorPanel = new WrapPanel();
            // null = 透明背景（与添加对话框一致，项未设颜色时默认选中透明而非强制蓝色）
            string? selectedColor = item.BackgroundColor;
            var accentBrush = (Brush)Application.Current.FindResource("BrushAccent");
            var presetColors = new[]
            {
                "#3498DB", "#2ECC71", "#E74C3C", "#9B59B6",
                "#F39C12", "#1ABC9C", "#E67E22", "#34495E",
                "#2980B9", "#27AE60", "#C0392B", "#8E44AD"
            };
            // 透明选项：清空 BackgroundColor，按钮不填充背景色
            var transparentSwatch = new Border
            {
                Width = 28, Height = 28,
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                BorderBrush = selectedColor == null ? accentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                Tag = null,
                ToolTip = Framework.Lang.T("common.none")
            };
            transparentSwatch.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 3,25 L 25,3"),
                Stroke = (Brush)Application.Current.FindResource("BrushTextMuted"),
                StrokeThickness = 2,
                Stretch = System.Windows.Media.Stretch.Fill
            };
            transparentSwatch.MouseLeftButtonUp += (s, ev) =>
            {
                selectedColor = null;
                foreach (UIElement child in colorPanel.Children)
                    if (child is Border b) b.BorderBrush = Brushes.Transparent;
                transparentSwatch.BorderBrush = accentBrush;
            };
            colorPanel.Children.Add(transparentSwatch);
            foreach (var color in presetColors)
            {
                var swatch = new Border
                {
                    Width = 28, Height = 28,
                    Margin = new Thickness(0, 0, 8, 8),
                    CornerRadius = new CornerRadius(6),
                    Background = (SolidColorBrush)new BrushConverter().ConvertFrom(color)!,
                    BorderBrush = color.Equals(selectedColor, StringComparison.OrdinalIgnoreCase) ? accentBrush : Brushes.Transparent,
                    BorderThickness = new Thickness(2),
                    Cursor = Cursors.Hand,
                    Tag = color
                };
                swatch.MouseLeftButtonUp += (s, ev) =>
                {
                    selectedColor = (string)swatch.Tag!;
                    foreach (UIElement child in colorPanel.Children)
                        if (child is Border b) b.BorderBrush = Brushes.Transparent;
                    swatch.BorderBrush = accentBrush;
                };
                colorPanel.Children.Add(swatch);
            }
            rootPanel.Children.Add(colorPanel);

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
                Padding = new Thickness(16, 8, 16, 8),
                Margin = new Thickness(0, 0, 10, 0)
            };
            var okBtn = new Button
            {
                Content = Framework.Lang.T("common.save"),
                Style = (Style)Application.Current.FindResource("PrimaryButtonStyle"),
                Padding = new Thickness(16, 8, 16, 8)
            };
            okBtn.Click += (s, ev) =>
            {
                item.Name = nameBox.Text.Trim();
                item.Icon = string.IsNullOrEmpty(iconBox.Text.Trim()) ? null : iconBox.Text.Trim();
                item.Target = targetBox.Text.Trim();
                item.UseAppMode = appModeSwitch.IsChecked == true;
                item.UseBuiltinBrowser = builtinSwitch.IsChecked == true;
                item.BackgroundColor = selectedColor;
                Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == groupId) ?? new QuickGroup());
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                // 更新按钮背景色（null/空 = 透明，文字同步换主题主色）
                Brush newBg;
                if (string.IsNullOrEmpty(item.BackgroundColor)) newBg = Brushes.Transparent;
                else
                {
                    try { newBg = (SolidColorBrush)new BrushConverter().ConvertFrom(item.BackgroundColor)!; }
                    catch { newBg = Brushes.SteelBlue; }
                }
                itemBtn.Background = newBg;
                itemBtn.Foreground = newBg == Brushes.Transparent
                    ? (Brush)Application.Current.FindResource("BrushTextMain")
                    : (Brush)Application.Current.FindResource("BrushItemButtonText");
                // 更新按钮显示（图标 + 名称，支持 emoji/路径图标）
                itemBtn.Content = BuildItemContent(item);
                dialog.Close();
            };
            cancelBtn.Click += (s, ev) => dialog.Close();
            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(okBtn);
            rootPanel.Children.Add(btnPanel);

            dialog.Content = rootPanel;
            dialog.ShowDialog();
        }

        public void ShowPickWindowDialog(string? targetGroupId)
        {
            // 采集候选窗口
            var candidates = new List<(IntPtr Hwnd, string Title, string? ExePath, string? ProcessName, string? ClassName)>();
            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                int len = NativeMethods.GetWindowTextLength(hWnd);
                if (len <= 0) return true;
                var sb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (string.IsNullOrWhiteSpace(title)) return true;

                string? exe = null;
                string? procName = null;
                try
                {
                    NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                    if (pid != 0)
                    {
                        var p = Process.GetProcessById((int)pid);
                        procName = p.ProcessName;
                        try { exe = p.MainModule?.FileName; } catch { }
                    }
                }
                catch { }

                string? className = null;
                try
                {
                    var csb = new StringBuilder(256);
                    NativeMethods.GetClassName(hWnd, csb, csb.Capacity);
                    className = csb.ToString();
                }
                catch { }

                candidates.Add((hWnd, title, exe, procName, className));
                return true;
            }, IntPtr.Zero);

            if (candidates.Count == 0) { ThemedMessageBox.Show(OwnerWindow, Framework.Lang.T("nativePanel.noSelectableWindowsDetected")); return; }

            var dialog = new SelectWindowDialog
            {
                Owner = OwnerWindow
            };
            dialog.PopulateCandidates(candidates);

            if (dialog.ShowDialog() == true)
            {
                string groupId = string.IsNullOrEmpty(targetGroupId)
                    ? Composition.AppContainer.Resolve<QuickGroupService>().GetOrCreateDefaultGroup()
                    : targetGroupId;

                foreach (var info in dialog.SelectedWindows)
                {
                    if (string.IsNullOrEmpty(info.ExePath)) continue;
                    var newItem = new QuickItem
                    {
                        Name = string.IsNullOrEmpty(info.ProcessName) ? info.Title : info.ProcessName,
                        Type = "program",
                        Target = info.ExePath,
                        UseAppMode = false,
                        WindowHandle = info.Hwnd,
                        Source = "window",
                        ShowInTaskbar = true
                    };
                    Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, newItem);
                    _host.TrackWindowHandle(info.Hwnd);
                }
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                LoadGroups();
            }
        }
}
