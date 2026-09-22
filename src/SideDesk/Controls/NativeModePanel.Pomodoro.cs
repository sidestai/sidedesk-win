using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SideDesk.Models;

namespace SideDesk.Controls
{
    /// <summary>
    /// 「番茄闹钟」卡片：番茄工作法计时器，支持 番茄钟/短休息/长休息 三阶段循环，
    /// 可自定义各阶段时长、自动切换下一阶段、到时闪烁/弹窗提醒，并统计当日完成番茄数。
    /// </summary>
    public partial class NativeModePanel
    {
        // 番茄闹钟主题色（番茄红）
        private static readonly SolidColorBrush PomodoroRedBrush = new(Color.FromRgb(0xE8, 0x56, 0x4F));

        private UIElement BuildPomodoroWidget(PanelItem item)
        {
            item.Pomodoro ??= new PomodoroSettings();
            var p = item.Pomodoro;
            p.EnsureTodayCount();

            // ===== 红色卡片容器（自包含，不依赖卡片背景色）=====
            var card = new Border
            {
                CornerRadius = Services.ThemeTokens.Radius(8),
                Background = PomodoroRedBrush,
                Padding = new Thickness(8, 8, 8, 10),
                Margin = new Thickness(0, 0, 0, 2)
            };

            var root = new StackPanel();
            card.Child = root;

            // ===== 顶部模式选择按钮（点击弹出浮动下拉框）=====
            var modeBtn = new Button
            {
                Content = GetPomodoroModeLabel(p.Mode) + " ▾",
                Height = 26,
                FontSize = FS(12),
                FontWeight = FontWeights.Bold,
                Background = Brushes.White,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(12, 3, 12, 3),
                Template = BuildPomodoroRectButtonTemplate(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(modeBtn);

            // ===== 圆形计时器区域（宽度自适应：Viewbox 随容器等比缩放，最大 100px）=====
            var timerContent = new Grid { Width = 100, Height = 100 };

            var ring = new Ellipse
            {
                Stroke = Brushes.White,
                StrokeThickness = 3,
                Fill = Brushes.Transparent
            };
            timerContent.Children.Add(ring);

            var timeDisplay = new TextBlock
            {
                Text = FormatPomodoroTime(p.GetRemaining()),
                FontSize = FS(22),
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            timerContent.Children.Add(timeDisplay);

            var timerBox = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                MaxWidth = 100,
                MaxHeight = 100,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 10),
                Child = timerContent
            };
            root.Children.Add(timerBox);

            // ===== 控制按钮行：开始/暂停 =====
            var controlsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };

            var startBtn = new Button
            {
                Content = p.IsRunning ? Framework.Lang.T("common.pause") : Framework.Lang.T("common.start"),
                Height = 28,
                FontSize = FS(13),
                FontWeight = FontWeights.Bold,
                Background = Brushes.White,
                Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(14, 4, 14, 4),
                Template = BuildPomodoroRectButtonTemplate()
            };

            controlsRow.Children.Add(startBtn);
            root.Children.Add(controlsRow);

            // ===== 状态行：今日完成番茄数 =====
            var statusText = new Emoji.Wpf.TextBlock
            {
                Text = BuildPomodoroStatus(p),
                FontSize = FS(11),
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            root.Children.Add(statusText);

            // ===== 模式切换逻辑（下拉菜单项共用）=====
            Action<string> switchMode = (mode) =>
            {
                if (p.Mode == mode) return;

                // 计时中或有进度时需确认
                bool hasProgress = p.IsRunning || p.GetRemaining().TotalSeconds < p.GetModeTotalSeconds();
                if (hasProgress)
                {
                    var result = MessageBox.Show(
                        Framework.Lang.T("nativePanel.switchModeResetConfirm"),
                        Framework.Lang.T("common.confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (result != MessageBoxResult.Yes) return;
                }

                p.IsRunning = false;
                p.StartTime = null;
                p.Mode = mode;
                p.RemainingSeconds = p.GetModeTotalSeconds();
                CardCtx.ConfigManager?.Save();

                modeBtn.Content = GetPomodoroModeLabel(mode) + " ▾";
                timeDisplay.Text = FormatPomodoroTime(p.GetRemaining());
                startBtn.Content = Framework.Lang.T("common.start");
            };

            // ===== 浮动下拉框：番茄钟 / 短休息 / 长休息 + 重置 =====
            var modeMenu = new ContextMenu { Style = (Style)FindResource("DarkContextMenuStyle") }; // 显式主题样式：手动 IsOpen 的菜单没有逻辑父，吃不到隐式样式（修 Windows 原生观感）
            foreach (var mode in new[] { "Work", "ShortBreak", "LongBreak" })
            {
                // 模式标签经 GetPomodoroModeLabel 走多语言（common.pomodoro/shortBreak/longBreak）
                var mi = new MenuItem { Header = GetPomodoroModeLabel(mode) };
                var capturedMode = mode;
                mi.Click += (s, e) => switchMode(capturedMode);
                modeMenu.Items.Add(mi);
            }

            // 重置：保持当前模式不变，仅将剩余时间重置为当前模式满时长
            Action resetTimer = () =>
            {
                p.IsRunning = false;
                p.StartTime = null;
                p.RemainingSeconds = p.GetModeTotalSeconds();
                CardCtx.ConfigManager?.Save();

                startBtn.Content = Framework.Lang.T("common.start");
                timeDisplay.Text = FormatPomodoroTime(p.GetRemaining());
            };

            modeMenu.Items.Add(new Separator());
            var resetMi = new MenuItem { Header = Framework.Lang.T("common.reset") };
            resetMi.Click += (s, e) => resetTimer();
            modeMenu.Items.Add(resetMi);

            // 点击按钮在下方弹出下拉框
            modeBtn.Click += (s, e) =>
            {
                modeMenu.PlacementTarget = modeBtn;
                modeMenu.Placement = PlacementMode.Bottom;
                modeMenu.IsOpen = true;
            };

            // ===== 开始/暂停 =====
            startBtn.Click += (s, e) =>
            {
                if (!p.IsRunning)
                {
                    // 启动 / 继续
                    if (p.GetRemaining().TotalSeconds <= 0)
                        p.RemainingSeconds = p.GetModeTotalSeconds();
                    p.IsRunning = true;
                    p.StartTime = DateTime.Now;
                    CardCtx.ConfigManager?.Save();

                    StartPomodoroTick(p, timeDisplay, startBtn, statusText);
                    startBtn.Content = Framework.Lang.T("common.pause");
                }
                else
                {
                    // 暂停：结算剩余
                    if (p.StartTime.HasValue)
                        p.RemainingSeconds = Math.Max(0, p.RemainingSeconds - (DateTime.Now - p.StartTime.Value).TotalSeconds);
                    p.IsRunning = false;
                    p.StartTime = null;
                    CardCtx.ConfigManager?.Save();

                    startBtn.Content = Framework.Lang.T("common.start");
                    timeDisplay.Text = FormatPomodoroTime(p.GetRemaining());
                }
            };

            // 运行中：恢复计时器刷新
            if (p.IsRunning)
            {
                StartPomodoroTick(p, timeDisplay, startBtn, statusText);
            }

            var module = CreateModuleControl(Framework.Lang.T("nativePanel.pomodoro"), item);
            var settingsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.pomodoroSettings") };
            settingsMi.Click += (s, e) => ShowPomodoroSettingsDialog(item);
            module.AddCustomMenuItem(settingsMi);
            module.SetContent(card);
            return module;
        }

        /// <summary>番茄闹钟每秒刷新</summary>
        private void StartPomodoroTick(PomodoroSettings p, TextBlock timeDisplay, Button startBtn,
            Emoji.Wpf.TextBlock statusText)
        {
            var dt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            dt.Tick += (s, e) =>
            {
                if (!p.IsRunning || p.StartTime == null)
                {
                    dt.Stop();
                    return;
                }

                var remaining = p.GetRemaining();
                timeDisplay.Text = FormatPomodoroTime(remaining);

                if (remaining.TotalSeconds <= 0)
                {
                    // 本阶段结束
                    dt.Stop();
                    OnPomodoroPhaseComplete(p, timeDisplay, startBtn, statusText);
                }
            };
            dt.Start();

            // 控件卸载时停止，避免定时器泄漏
            timeDisplay.Unloaded += (s, e) => dt.Stop();
        }

        /// <summary>阶段结束处理：统计、提醒、切换到下一阶段</summary>
        private void OnPomodoroPhaseComplete(PomodoroSettings p, TextBlock timeDisplay, Button startBtn,
            Emoji.Wpf.TextBlock statusText)
        {
            bool wasWork = p.Mode == "Work";

            if (wasWork)
            {
                p.EnsureTodayCount();
                p.CompletedCount++;

                // 每日活跃记录：固定向内置类型「番茄」当日数值 +1（作用域跟随当前窗口，后端不存在时自动建行）
                {
                    string? corpId = CardCtx.CurrentConfig?.OwnerType == "team" ? CardCtx.CurrentConfig?.CorpId : null;
                    _ = Services.DailyActivityService.Instance.AddAsync(corpId, Services.DailyActivityTypes.Pomodoro, DateTime.Now, 1);
                }
            }

            // 决定下一阶段
            string nextMode;
            if (wasWork)
                nextMode = (p.CompletedCount % Math.Max(1, p.LongBreakInterval) == 0) ? "LongBreak" : "ShortBreak";
            else
                nextMode = "Work";

            p.IsRunning = false;
            p.StartTime = null;
            p.Mode = nextMode;
            p.RemainingSeconds = p.GetModeTotalSeconds();
            CardCtx.ConfigManager?.Save();

            // 提醒
            if (p.RemindFlash)
                FlashMainWindow();
            if (p.RemindPopup)
                ShowPomodoroPopup(wasWork, p);

            if (p.AutoStartNext)
            {
                // 自动开始下一阶段（重绘时自动恢复计时）
                p.IsRunning = true;
                p.StartTime = DateTime.Now;
            }

            // 刷新页签样式需要重绘整个卡片（页签引用不在此作用域）；
            // 若 AutoStartNext，重绘时 BuildPomodoroWidget 会检测 IsRunning 自动恢复计时
            RenderPanels();
        }

        // ==================== 对话框 ====================

        /// <summary>番茄钟设置对话框：各阶段时长 + 行为选项</summary>
        private void ShowPomodoroSettingsDialog(PanelItem panelItem)
        {
            panelItem.Pomodoro ??= new PomodoroSettings();
            var p = panelItem.Pomodoro;

            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.pomodoroSettings"),
                Width = 360,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Owner = Window.GetWindow(this)
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(16) };
            TextBlock MakeLabel(string t) => new Emoji.Wpf.TextBlock
            {
                Text = t,
                Foreground = (Brush)FindResource("BrushTextMain"),
                Margin = new Thickness(0, 0, 0, 4)
            };

            // 各阶段时长
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.pomodoroMinutes")));
            var workBox = new TextBox { Text = p.WorkMinutes.ToString(), Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(workBox);

            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.shortBreakMinutes")));
            var shortBox = new TextBox { Text = p.ShortBreakMinutes.ToString(), Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(shortBox);

            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.longBreakMinutes")));
            var longBox = new TextBox { Text = p.LongBreakMinutes.ToString(), Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(longBox);

            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.longBreakInterval")));
            var intervalBox = new TextBox { Text = p.LongBreakInterval.ToString(), Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(intervalBox);

            // 行为选项
            root.Children.Add(MakeLabel(Framework.Lang.T("common.behavior")));
            var autoChk = new CheckBox { Content = Framework.Lang.T("nativePanel.autoStartNextPhase"), IsChecked = p.AutoStartNext, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(autoChk);
            var flashChk = new CheckBox { Content = Framework.Lang.T("nativePanel.flashOnFinish"), IsChecked = p.RemindFlash, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(flashChk);
            var popupChk = new CheckBox { Content = Framework.Lang.T("nativePanel.popupOnFinish"), IsChecked = p.RemindPopup, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 16) };
            root.Children.Add(popupChk);

            // ===== 每日活跃记录说明（固定类型「番茄」，每完成一个番茄当日数值 +1）=====
            root.Children.Add(MakeLabel(Framework.Lang.T("settings.dailyActivityRecords")));
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.pomodoroAutoRecordHint", Services.DailyActivityTypes.Pomodoro),
                Foreground = (Brush)FindResource("BrushTextSec"),
                FontSize = FS(12),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                if (!int.TryParse(workBox.Text, out int work) || work < 1) work = 25;
                if (!int.TryParse(shortBox.Text, out int shortBrk) || shortBrk < 1) shortBrk = 5;
                if (!int.TryParse(longBox.Text, out int longBrk) || longBrk < 1) longBrk = 15;
                if (!int.TryParse(intervalBox.Text, out int interval) || interval < 1) interval = 4;

                bool durationChanged = p.WorkMinutes != work || p.ShortBreakMinutes != shortBrk || p.LongBreakMinutes != longBrk;
                p.WorkMinutes = work;
                p.ShortBreakMinutes = shortBrk;
                p.LongBreakMinutes = longBrk;
                p.LongBreakInterval = interval;
                p.AutoStartNext = autoChk.IsChecked ?? false;
                p.RemindFlash = flashChk.IsChecked ?? true;
                p.RemindPopup = popupChk.IsChecked ?? true;

                if (durationChanged && !p.IsRunning)
                {
                    // 时长变更且未在运行：重置当前阶段剩余时间
                    p.RemainingSeconds = p.GetModeTotalSeconds();
                }

                CardCtx.ConfigManager?.Save();
                RenderPanels();
                dialog.DialogResult = true;
            };
            cancelBtn.Click += (s, e) => dialog.DialogResult = false;
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        /// <summary>阶段结束弹窗提醒</summary>
        private void ShowPomodoroPopup(bool wasWork, PomodoroSettings p)
        {
            var popup = new Window
            {
                Title = wasWork ? Framework.Lang.T("nativePanel.pomodoroCompleted") : Framework.Lang.T("nativePanel.breakOver"),
                Width = 300,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = true,
                Topmost = true,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            popup.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(popup);

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = wasWork ? Framework.Lang.T("nativePanel.pomodoroComplete") : Framework.Lang.T("nativePanel.breakOverEmoji"),
                FontSize = FS(18),
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("BrushTextMain"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            });
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = wasWork
                    ? Framework.Lang.TF("nativePanel.pomodoroDayComplete", p.CompletedCount)
                    : Framework.Lang.T("nativePanel.breakComplete"),
                FontSize = FS(13),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            // 不设固定宽高：PrimaryButtonStyle 自带 16,8 内边距，
            // 强制 Height=28 会把文字裁掉，改为由内容自适应
            var okBtn = new Button
            {
                Content = Framework.Lang.T("common.gotIt"),
                MinWidth = 80,
                HorizontalAlignment = HorizontalAlignment.Center,
                Style = (Style)Application.Current.FindResource("PrimaryButtonStyle")
            };
            okBtn.Click += (s, e) => popup.Close();
            root.Children.Add(okBtn);

            popup.Content = root;
            popup.Show();
            popup.Activate();
        }

        // ==================== 工具方法 ====================

        /// <summary>模式显示名称</summary>
        private static string GetPomodoroModeLabel(string mode) => mode switch
        {
            "ShortBreak" => Framework.Lang.T("common.shortBreak"),
            "LongBreak" => Framework.Lang.T("common.longBreak"),
            _ => Framework.Lang.T("common.pomodoro")
        };

        /// <summary>矩形按钮模板：白色圆角背景（开始/暂停按钮），宽度随内容自适应（绑定 Padding）</summary>
        private static ControlTemplate BuildPomodoroRectButtonTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.CornerRadiusProperty, Services.ThemeTokens.Radius(5));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetValue(TextBlock.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
            presenter.SetValue(TextBlock.FontSizeProperty, new TemplateBindingExtension(Control.FontSizeProperty));
            presenter.SetValue(TextBlock.FontWeightProperty, new TemplateBindingExtension(Control.FontWeightProperty));
            border.AppendChild(presenter);
            template.VisualTree = border;
            return template;
        }

        /// <summary>格式化番茄钟时间：MM:SS（分钟可超过 59，如 60:00）</summary>
        private static string FormatPomodoroTime(TimeSpan ts)
        {
            var c = TimeSpan.FromSeconds(Math.Ceiling(ts.TotalSeconds)); // 天花板防跳秒（同 FormatCountdown）
            return $"{(int)c.TotalMinutes:D2}:{c.Seconds:D2}";
        }

        /// <summary>状态行文字：今日完成数 + 当前阶段提示</summary>
        private static string BuildPomodoroStatus(PomodoroSettings p)
        {
            var modeLabel = p.Mode switch
            {
                "ShortBreak" => Framework.Lang.T("nativePanel.onShortBreak"),
                "LongBreak" => Framework.Lang.T("nativePanel.onLongBreak"),
                _ => Framework.Lang.T("nativePanel.focusing")
            };
            string status = p.IsRunning ? $"🍅 × {p.CompletedCount}  |  {modeLabel}" : $"🍅 × {p.CompletedCount}";
            return status;
        }
    }
}
