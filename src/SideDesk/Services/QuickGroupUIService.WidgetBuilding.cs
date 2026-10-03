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
 * QuickGroupUIService 文件级拆分（#90 批 1b）：Module Widget Building region。
 * 同上：文件级减负，非耦合级解耦。
 */
public partial class QuickGroupUIService
{
        #region Module Widget Building

        /// <summary>
        /// 构建卡片widget（便签、计时器等）；面板类型不受支持时返回 null。
        /// </summary>
        private FrameworkElement? BuildModuleWidget(PanelItem panel, string groupId)
        {
            switch (panel.Type)
            {
                case PanelType.StickyNotes:
                    return BuildStickyNotesModule(panel, groupId);
                case PanelType.Timer:
                    return BuildTimerModule(panel, groupId);
                case PanelType.Countdown:
                    return BuildCountdownModule(panel, groupId);
                case PanelType.Clipboard:
                    return BuildClipboardModule(panel, groupId);
                case PanelType.UsageStats:
                    return BuildUsageStatsModule(panel, groupId);
                case PanelType.AIChat:
                    return BuildAIChatModule(panel, groupId);
                case PanelType.SystemMonitor:
                    return BuildSystemMonitorModule(panel, groupId);
                case PanelType.FileArea:
                    return BuildFileAreaModule(panel, groupId);
                case PanelType.DataDashboard:
                    return BuildDataDashboardModule(panel, groupId);
                case PanelType.Plugin:
                    return BuildPluginModule(panel, groupId);
                default:
                    return null;
            }
        }

        private FrameworkElement BuildStickyNotesModule(PanelItem panel, string groupId)
        {
            // 初始化便签列表
            if (panel.StickyNotes == null)
            {
                panel.StickyNotes = new List<StickyNote>();
            }

            var container = new StackPanel();

            // 添加便签按钮
            var addBtn = new Button
            {
                Content = Framework.Lang.T("nativePanel.addStickyNote"),
                Height = 28,
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand
            };
            addBtn.Click += (s, e) =>
            {
                var note = new StickyNote();
                panel.StickyNotes.Insert(0, note);
                QuickGroupManager.Save();
                LoadGroups();
            };
            container.Children.Add(addBtn);

            // 便签列表
            foreach (var note in panel.StickyNotes)
            {
                container.Children.Add(BuildStickyNoteItem(note, panel));
            }

            return WrapWithThemeBackground(container);
        }

        /// <summary>解析 #RRGGBB 颜色串为画刷（调用点均为固定字面量；解析失败退回透明）</summary>
        private static Brush ParseBrush(string hex) =>
            new BrushConverter().ConvertFrom(hex) as Brush ?? Brushes.Transparent;

        private FrameworkElement BuildStickyNoteItem(StickyNote note, PanelItem panel)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };

            // 删除按钮
            var delBtn = new Button
            {
                Content = "×",
                Width = 20,
                Height = 20,
                FontSize = 14,
                Background = Brushes.Transparent,
                Foreground = ParseBrush("#FF6B6B"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            row.Children.Add(delBtn);

            // 文本预览
            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = string.IsNullOrEmpty(note.Content) ? Framework.Lang.T("common.emptyNote") : note.Content,
                Foreground = ParseBrush("#CCCCCC"),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 200,
                ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
            };
            row.Children.Add(textBlock);

            delBtn.Click += (s, e) =>
            {
                panel.StickyNotes?.RemoveAll(n => n.Id == note.Id);
                QuickGroupManager.Save();
                LoadGroups();
                e.Handled = true;
            };

            return row;
        }

        private FrameworkElement BuildTimerModule(PanelItem panel, string groupId)
        {
            // 初始化计时器列表
            panel.TimerItems ??= new List<TimerItem>();

            var container = new StackPanel();

            // ✅ SkipWrapper=true 时不显示外层容器（标题+添加按钮），直接返回计时器卡片
            if (!panel.SkipWrapper)
            {
                // 添加计时器按钮
                var addBtn = new Button
                {
                    Content = Framework.Lang.T("nativePanel.addTimerButton"),
                    Height = 28,
                    Margin = new Thickness(0, 0, 0, 8),
                    Cursor = Cursors.Hand
                };
                addBtn.Click += (s, e) =>
                {
                    panel.TimerItems.Add(new TimerItem());
                    QuickGroupManager.Save();
                    LoadGroups();
                };
                container.Children.Add(addBtn);
            }

            // 渲染每个计时器
            foreach (var timer in panel.TimerItems)
            {
                container.Children.Add(BuildTimerCard(timer, panel));
            }

            return WrapWithThemeBackground(container);
        }

        private FrameworkElement BuildCountdownModule(PanelItem panel, string groupId)
        {
            panel.CountdownItems ??= new List<CountdownItem>();

            var container = new StackPanel();

            if (panel.CountdownItems.Count == 0)
            {
                container.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noCountdownsUseThe"),
                    Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                    FontSize = 11,
                    Opacity = 0.7,
                    Margin = new Thickness(4)
                });
            }

            foreach (var cd in panel.CountdownItems)
            {
                var remaining = cd.GetRemaining();
                var status = cd.IsFinished ? Framework.Lang.T("nativePanel.overdue") : cd.IsRunning ? Framework.Lang.T("nativePanel.inProgress") : Framework.Lang.T("nativePanel.notStarted");
                container.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = $"{cd.Name}  {(int)remaining.TotalHours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}  {status}",
                    Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                    FontSize = 12,
                    Margin = new Thickness(4, 2, 4, 2)
                });
            }

            return WrapWithThemeBackground(container);
        }

        private FrameworkElement BuildTimerCard(TimerItem timer, PanelItem panel)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 3)
            };
            ApplyModuleBackground(card);

            var mainStack = new StackPanel();
            
            // 时间显示（先声明，供 toggleBtn 的点击事件引用）
            var timeDisplay = new Emoji.Wpf.TextBlock
            {
                Text = FormatTimeSpan(timer.GetElapsed()),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 3)
            };
            // 用 Viewbox 包裹实现自适应缩放：时间超长时自动缩小字号以完整显示
            var timeBox = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = timeDisplay
            };
            
            // 标题行
            var titleRow = new DockPanel();
            var titleLabel = new Emoji.Wpf.TextBlock
            {
                Text = string.IsNullOrEmpty(timer.Name) ? Framework.Lang.T("nativePanel.newTimer") : timer.Name,
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(titleLabel);
            
            // 开始/停止圆钮（放在标题右侧）
            var toggleBtn = new Button
            {
                Content = timer.IsRunning ? "⏹" : "▶",
                Width = 22,
                Height = 22,
                FontSize = 10,
                Background = timer.IsRunning ? Brushes.IndianRed : new SolidColorBrush(Color.FromRgb(52, 152, 219)),
                Foreground = (Brush)Application.Current.FindResource("BrushAccentText"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(0),
                Template = new ControlTemplate(typeof(Button))
                {
                    VisualTree = new FrameworkElementFactory(typeof(Border))
                }
            };
            // 用圆角 Border 包裹实现圆形按钮效果
            var toggleBtnBorder = new Border
            {
                CornerRadius = new CornerRadius(11),
                Child = toggleBtn
            };
            DockPanel.SetDock(toggleBtnBorder, Dock.Right);
            toggleBtn.Click += (s, e) =>
            {
                if (!timer.IsRunning)
                {
                    timer.IsRunning = true;
                    timer.StartTime = DateTime.Now;
                    QuickGroupManager.Save();
                    StartTimerUpdate(timer, timeDisplay, panel, toggleBtn);
                    toggleBtn.Content = "⏹";
                    toggleBtn.Background = Brushes.IndianRed;
                }
                else
                {
                    if (timer.StartTime.HasValue)
                        timer.ElapsedTime += (DateTime.Now - timer.StartTime.Value);
                    timer.IsRunning = false;
                    timer.StartTime = null;
                    AccumulateToDailyRecord(timer);
                    QuickGroupManager.Save();
                    LoadGroups();
                }
            };
            titleRow.Children.Add(toggleBtnBorder);
            
            // 编辑按钮
            var editBtn = new Button
            {
                Content = "",
                Width = 24,
                Height = 24,
                FontSize = 12,
                Background = Brushes.Transparent,
                Foreground = ParseBrush("#9CA3AF"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            DockPanel.SetDock(editBtn, Dock.Right);
            editBtn.Click += (s, e) => ShowEditTimerDialog(timer, panel);
            titleRow.Children.Add(editBtn);
            
            mainStack.Children.Add(titleRow);
            mainStack.Children.Add(timeBox);
            
            // 今日统计
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            if (timer.DailyRecords.TryGetValue(today, out int todaySeconds) && todaySeconds > 0)
            {
                var todayText = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.TF("nativePanel.today", FormatTimeSpan(TimeSpan.FromSeconds(todaySeconds))),
                    Foreground = ParseBrush("#9CA3AF"),
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                mainStack.Children.Add(todayText);
            }

            card.Child = mainStack;
            return card;
        }

        private void StartTimerUpdate(TimerItem timer, TextBlock display, PanelItem panel, Button toggleBtn)
        {
            var timerObj = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            timerObj.Tick += (s, e) =>
            {
                if (!timer.IsRunning)
                {
                    timerObj.Stop();
                    return;
                }
                display.Text = FormatTimeSpan(timer.GetElapsed());
            };
            timerObj.Start();
        }

        private void ShowEditTimerDialog(TimerItem timer, PanelItem panel)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editTimer"),
                Width = 380,
                Height = 240,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain")
            };

            var rootPanel = new StackPanel { Margin = new Thickness(16) };

            // 标题
            var titleText = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.editTimer"),
                FontSize = (double)Application.Current.FindResource("FontSizeSubtitle"),
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                Margin = new Thickness(0, 0, 0, 16)
            };
            rootPanel.Children.Add(titleText);

            // 名称标签
            var nameLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.name"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmallPlus"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                Margin = new Thickness(0, 0, 0, 6)
            };
            rootPanel.Children.Add(nameLabel);

            // 名称输入框
            var nameBox = new TextBox
            {
                Text = timer.Name,
                Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle"),
                Margin = new Thickness(0, 0, 0, 16)
            };
            rootPanel.Children.Add(nameBox);

            // 超时标签
            var timeoutLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.timeoutSeconds"),
                FontSize = (double)Application.Current.FindResource("FontSizeSmallPlus"),
                Foreground = (Brush)Application.Current.FindResource("BrushTextSec"),
                Margin = new Thickness(0, 0, 0, 6)
            };
            rootPanel.Children.Add(timeoutLabel);

            // 超时输入框
            var timeoutBox = new TextBox
            {
                Text = timer.TimeoutSeconds > 0 ? timer.TimeoutSeconds.ToString() : "",
                Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle"),
                Margin = new Thickness(0, 0, 0, 20)
            };
            rootPanel.Children.Add(timeoutBox);

            // 按钮区域
            var btnPanel = new StackPanel 
            { 
                Orientation = Orientation.Horizontal, 
                HorizontalAlignment = HorizontalAlignment.Right 
            };

            var cancelBtn = new Button
            {
                Content = Framework.Lang.T("common.cancel"),
                Style = (Style)Application.Current.FindResource("StandardButtonStyle"),
                Width = 75,
                Margin = new Thickness(0, 0, 10, 0)
            };
            cancelBtn.Click += (s, e) => dialog.Close();

            var saveBtn = new Button
            {
                Content = Framework.Lang.T("common.save"),
                Style = (Style)Application.Current.FindResource("PrimaryButtonStyle"),
                Width = 75
            };
            saveBtn.Click += (s, e) =>
            {
                timer.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? Framework.Lang.T("common.timer") : nameBox.Text.Trim();
                if (int.TryParse(timeoutBox.Text, out int timeout) && timeout > 0)
                {
                    timer.TimeoutSeconds = timeout;
                }
                QuickGroupManager.Save();
                LoadGroups();
                dialog.Close();
            };

            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(saveBtn);
            rootPanel.Children.Add(btnPanel);

            dialog.Content = rootPanel;
            dialog.ShowDialog();
        }

        private string FormatTimeSpan(TimeSpan ts)
        {
            if (ts.TotalHours >= 1)
                return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
            return $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }

        private void AccumulateToDailyRecord(TimerItem timer)
        {
            var elapsed = timer.GetElapsed();
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!timer.DailyRecords.ContainsKey(today))
                timer.DailyRecords[today] = 0;
            timer.DailyRecords[today] += (int)elapsed.TotalSeconds;
        }

        // 其他卡片的占位实现
        private FrameworkElement BuildClipboardModule(PanelItem panel, string groupId) => WrapWithThemeBackground(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.clipboardFavorites"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), Margin = new Thickness(8) });
        private FrameworkElement BuildUsageStatsModule(PanelItem panel, string groupId) => WrapWithThemeBackground(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.usageStatistics"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), Margin = new Thickness(8) });
        private FrameworkElement BuildAIChatModule(PanelItem panel, string groupId) => WrapWithThemeBackground(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.aiChat"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), Margin = new Thickness(8) });
        private FrameworkElement BuildSystemMonitorModule(PanelItem panel, string groupId) => WrapWithThemeBackground(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.systemInfo"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), Margin = new Thickness(8) });
        private FrameworkElement BuildFileAreaModule(PanelItem panel, string groupId) => WrapWithThemeBackground(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.fileArea"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), Margin = new Thickness(8) });
        private FrameworkElement BuildDataDashboardModule(PanelItem panel, string groupId) => WrapWithThemeBackground(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.dataDashboard"), Foreground = (Brush)Application.Current.FindResource("BrushTextMain"), Margin = new Thickness(8) });

        private FrameworkElement BuildPluginModule(PanelItem panel, string groupId)
        {
            var pluginId = panel.PluginId;
            if (string.IsNullOrEmpty(pluginId))
                return WrapWithThemeBackground(new TextBlock { Text = Framework.Lang.T("nativePanel.noPluginSpecified"), Opacity = 0.6, Margin = new Thickness(8) });

            var loader = Composition.AppContainer.Resolve<Plugins.PluginLoaderService>();
            var ui = loader.CreatePluginUI(pluginId);
            if (ui == null)
                return WrapWithThemeBackground(new TextBlock { Text = Framework.Lang.TF("market.pluginNotLoaded", pluginId), Opacity = 0.6, Margin = new Thickness(8) });

            // UIElement 包装为 FrameworkElement
            var host = ui as FrameworkElement ?? new ContentControl { Content = ui };
            return WrapWithThemeBackground(host);
        }

        private FrameworkElement BuildItemButton(QuickItem item, string groupId, bool listMode = false, bool largeIcon = false, Action? afterClick = null)
        {
            var panel = new DockPanel { Margin = new Thickness(2), Tag = item.Id, VerticalAlignment = VerticalAlignment.Top };

            // 背景色：null/空 = 透明背景（文字改用主题主色保证可读；无效色值才回退 SteelBlue）
            Brush bgBrush;
            if (string.IsNullOrEmpty(item.BackgroundColor))
            {
                bgBrush = Brushes.Transparent;
            }
            else
            {
                try { bgBrush = (SolidColorBrush)new BrushConverter().ConvertFrom(item.BackgroundColor)!; }
                catch { bgBrush = Brushes.SteelBlue; }
            }

            var btn = new Button
            {
                Padding = new Thickness(6, 4, 6, 4),
                Background = bgBrush,
                Foreground = bgBrush == Brushes.Transparent
                    ? (Brush)Application.Current.FindResource("BrushTextMain")
                    : (Brush)Application.Current.FindResource("BrushItemButtonText"),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                // UniformGrid 会把剩余高度均分到各行，默认 Stretch 会把按钮纵向拉高、行间距变大；
                // 顶部对齐保持按钮自然高度，项与项紧凑排列（水平方向仍铺满单元格）
                VerticalAlignment = VerticalAlignment.Top,
                FontSize = 11,
                AllowDrop = true
            };

            // 程序项图标预检：并发提取风暴（选择弹窗对上百程序同时 Task.Run 提图标）下，
            // 单次 ExtractAssociatedIcon 可能瞬时失败返回 null → 按钮只渲染文字无图标。
            // 此处先探测能否解析；解析不到则稍后后台重试自愈，避免"刚添加图标空白、重启才恢复"。
            string? programIconPath = null;
            bool ScheduleProgramIconHeal = false;
            if (item.Type == "program" && (string.IsNullOrEmpty(item.Icon) || FaviconService.IsPathIcon(item.Icon)))
            {
                programIconPath = (!string.IsNullOrEmpty(item.Icon) && FaviconService.IsPathIcon(item.Icon))
                    ? item.Icon : item.Target;
                if (!string.IsNullOrEmpty(programIconPath) && FaviconService.LoadFileIcon(programIconPath) == null)
                    ScheduleProgramIconHeal = true;
                else
                    programIconPath = null; // 已能解析，无需自愈
            }

            // 网址项图标预检：快捷项图标存的是本地缓存的 favicon 文件路径，文件可能被清理
            // （清缓存/换机/云端同步下来但文件不在本机）或添加时从未抓到 → 图标空白只剩文字。
            // 此处探测能否加载；不能则后台按网址(Target)重新抓取 favicon 回填，避免“图标空白需重新添加”。
            // 仅对 http(s) 网址、且图标为空或为路径图标时触发；用户自设 emoji 图标不重抓。
            bool ScheduleUrlIconHeal = false;
            if (item.Type == "url"
                && (item.Target ?? "").StartsWith("http", StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(item.Icon) || FaviconService.IsPathIcon(item.Icon)))
            {
                if (string.IsNullOrEmpty(item.Icon) || FaviconService.LoadFileIcon(item.Icon) == null)
                    ScheduleUrlIconHeal = true;
            }

            // 按钮内容：大图标模式 = 桌面快捷方式风格（纯大图标在上、名称在下、无按钮背景）；列表/弹出模式横向图标+名称且文字左对齐
            if (largeIcon)
            {
                btn.Content = BuildLargeIconContent(item);
                btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                btn.Padding = new Thickness(2, 6, 2, 4);
                // 纯图标风格：去掉按钮背景色，名称用主题文字色（同桌面快捷方式，无边框包裹）
                btn.Background = Brushes.Transparent;
                btn.Foreground = (Brush)Application.Current.FindResource("BrushTextMain");
            }
            else
            {
                btn.Content = BuildItemContent(item, HorizontalAlignment.Left);
                if (listMode)
                {
                    // 列表模式/弹出菜单模式的项文字左对齐（而非居中），符合菜单/列表常规阅读习惯
                    btn.HorizontalContentAlignment = HorizontalAlignment.Left;
                    btn.Padding = new Thickness(6, 3, 6, 3);
                }
            }

            // 圆角样式（保留每项自定义背景色与拖拽高亮边框）
            var roundedStyle = Application.Current.TryFindResource("QuickItemButtonStyle") as Style;
            if (roundedStyle != null) btn.Style = roundedStyle;

            // 程序图标缺失 → 后台重试提取，成功后回 UI 线程刷新按钮内容（不阻塞、无需重启）
            if (ScheduleProgramIconHeal && programIconPath != null)
                HealProgramIconAsync(btn, item, programIconPath, largeIcon);

            // 网址图标缓存文件丢失/从未抓取 → 后台按网址重新抓取 favicon，成功后回填持久化并刷新按钮
            if (ScheduleUrlIconHeal)
                HealUrlIconAsync(btn, item, largeIcon);
            
            // 长按抓取拖拽（#93 与卡片同款）：按住 ≥450ms 抓起、短按=点击打开、等待期移动=划动取消
            bool isDragging = false;
            Controls.LongPressDrag.Attach(btn, () =>
            {
                if (isDragging) return;
                isDragging = true;
                btn.Opacity = 0.65; // 抓起反馈
                try
                {
                    var dragData = new DataObject("QuickItemId", item.Id);
                    dragData.SetData("QuickItemGroupId", groupId);
                    DragDrop.DoDragDrop(btn, dragData, DragDropEffects.Move);
                }
                finally { isDragging = false; btn.Opacity = 1; }
            });

            // 拖拽进入：显示可放置提示
            btn.DragEnter += (s, ev) =>
            {
                if (ev.Data.GetDataPresent("QuickItemId"))
                {
                    ev.Effects = DragDropEffects.Move;
                    btn.BorderBrush = ActiveHighlightBorder;
                    ev.Handled = true;
                }
            };
            
            // 拖拽离开：恢复真实高亮态（若该按钮本就是前台窗口，黄框不能被拖拽提示抹掉）
            btn.DragLeave += (s, ev) =>
            {
                if (ev.Data.GetDataPresent("QuickItemId"))
                {
                    RestoreItemBorder(btn);
                    ev.Handled = true;
                }
            };
            
            // 放下：组内拖拽调序，跨分组移动项到目标分组末尾
            btn.Drop += (s, ev) =>
            {
                RestoreItemBorder(btn);
                if (!ev.Data.GetDataPresent("QuickItemId")) return;
                ev.Handled = true;

                string draggedItemId = (string)ev.Data.GetData("QuickItemId");
                string sourceGroupId = (string)ev.Data.GetData("QuickItemGroupId");

                if (sourceGroupId == groupId)
                {
                    // 组内调序：先查目标位置再移除被拖项（同一列表移除会使索引偏移）
                    var targetGroup = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == groupId);
                    var items = targetGroup?.Items;
                    if (items == null) return;
                    var dragged = items.FirstOrDefault(i => i.Id == draggedItemId);
                    if (dragged == null || dragged.Id == item.Id) return;

                    int targetIdx = items.IndexOf(item);
                    if (targetIdx < 0) return;
                    // 单列按落点上下半区决定插前/插后；多列网格按左右半区（行优先流式布局）
                    var pos = ev.GetPosition(btn);
                    bool singleColumn = targetGroup!.Columns <= 1 || listMode;
                    bool after = singleColumn ? pos.Y > btn.ActualHeight / 2 : pos.X > btn.ActualWidth / 2;

                    items.Remove(dragged);
                    int idx2 = items.IndexOf(item);
                    if (idx2 >= 0)
                        items.Insert(after ? idx2 + 1 : idx2, dragged);
                    else
                        items.Add(dragged);

                    QuickGroupManager.ReindexItems(groupId);
                    QuickGroupManager.Save();
                    LoadGroups();
                    return;
                }

                // 跨分组：先取被拖项引用再移除（RemoveItem 后源列表已无该项，顺序颠倒会丢失项目）
                var sourceGroup = QuickGroupManager.GetAll().FirstOrDefault(g => g.Id == sourceGroupId);
                var draggedItem = sourceGroup?.Items.FirstOrDefault(i => i.Id == draggedItemId);
                if (draggedItem == null) return;

                QuickGroupManager.RemoveItem(sourceGroupId, draggedItemId);
                QuickGroupManager.AddItem(groupId, draggedItem);
                QuickGroupManager.Save();
                LoadGroups();
            };
            
            btn.Click += (s, ev) => { OpenQuickItem(item); afterClick?.Invoke(); };

            // 置顶标记：白色小圆点
            var pinDot = new System.Windows.Shapes.Ellipse
            {
                Width = 4, Height = 4,
                Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0),
                Visibility = item.AlwaysOnTop ? Visibility.Visible : Visibility.Collapsed
            };

            var grid = new Grid();
            grid.Children.Add(btn);
            grid.Children.Add(pinDot);
            panel.Children.Add(grid);

            _itemButtonRefs.Add(new ItemButtonRef { Item = item, Button = btn, BaseBackground = bgBrush });

            // 右键菜单
            var menu = new ContextMenu();
            var editItem = new MenuItem { Header = Framework.Lang.T("common.edit") };
            editItem.Click += (s, ev) => Dlgs.ShowEditItemDialog(item, groupId, btn);
            menu.Items.Add(editItem);

            var topmostItem = new MenuItem { Header = Framework.Lang.T("nativePanel.alwaysOnTop"), IsCheckable = true, IsChecked = item.AlwaysOnTop };
            topmostItem.Click += (s, ev) => { item.AlwaysOnTop = topmostItem.IsChecked; pinDot.Visibility = item.AlwaysOnTop ? Visibility.Visible : Visibility.Collapsed; ApplyTopmostIfPossible(item); QuickGroupManager.Save(); };
            menu.Items.Add(topmostItem);

            var taskbarItem = new MenuItem { Header = Framework.Lang.T("common.showInTaskbar"), IsCheckable = true, IsChecked = item.ShowInTaskbar };
            taskbarItem.Click += (s, ev) => { item.ShowInTaskbar = taskbarItem.IsChecked; ApplyTaskbarVisibility(item); QuickGroupManager.Save(); };
            menu.Items.Add(taskbarItem);

            var closeItem = new MenuItem { Header = Framework.Lang.T("common.closeWindow") };
            closeItem.Click += (s, ev) => CloseItemWindow(item);
            menu.Items.Add(closeItem);
            menu.Items.Add(new Separator());

            var delItem = new MenuItem { Header = Framework.Lang.T("common.delete") };
            delItem.Click += (s, ev) =>
            {
                QuickGroupManager.RemoveItem(groupId, item.Id);
                QuickGroupManager.Save();
                _itemButtonRefs.RemoveAll(r => r.Item == item);
                (panel.Parent as UniformGrid)?.Children.Remove(panel);
                UpdateGroupTitleCount(groupId);
            };
            menu.Items.Add(delItem);

            menu.Opened += (s, ev) =>
            {
                topmostItem.IsChecked = item.AlwaysOnTop;
                taskbarItem.IsChecked = item.ShowInTaskbar;
                closeItem.IsEnabled = item.WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(item.WindowHandle);
            };
            btn.ContextMenu = menu;

            return panel;
        }

        /// <summary>拖拽提示结束后按真实高亮态恢复按钮边框（活动窗口=黄框，否则透明），避免拖拽路径抹掉前台高亮</summary>
        private void RestoreItemBorder(Button btn)
        {
            var r = _itemButtonRefs.FirstOrDefault(x => x.Button == btn);
            btn.BorderBrush = (r != null && r.IsActive) ? ActiveHighlightBorder : Brushes.Transparent;
        }

        #endregion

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

}
