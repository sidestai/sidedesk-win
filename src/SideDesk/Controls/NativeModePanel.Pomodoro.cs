// 本文件几乎全部为番茄设置/弹层与菜单（Show 即弃或短存）：取色快照有意为之，不随换肤刷新（#368 批 A 豁免口径）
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
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.Controls
{
    /// <summary>
    /// 「番茄闹钟」卡片（P3 Sidecar 批次后剩宿主侧的一半）：计时引擎已迁入
    /// PomodoroSidecar 进程（contracts/pomodoro/v1），卡片构建/菜单/镜像在
    /// NativeModePanel.PomodoroCard.cs；本文件只剩设置对话框与阶段结束弹窗提醒。
    /// </summary>
    public partial class NativeModePanel
    {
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

        /// <summary>
        /// 模式切换/重置下拉（迁移自旧 BuildPomodoroWidget 的浮动菜单；有进度时的确认对话框
        /// 保留在宿主 —— 模块侧 mode.set 无条件重置，问询是宿主职责）。
        /// </summary>
        private void OpenPomodoroModeMenu(PanelItem item, PomodoroModuleService svc, UIElement? anchor)
        {
            var p = item.Pomodoro;
            if (p == null) return;

            var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenuStyle") };   // 显式主题样式：手动 IsOpen 的菜单没有逻辑父，吃不到隐式样式（旧注释保留）
            foreach (var mode in new[] { "Work", "ShortBreak", "LongBreak" })
            {
                var captured = mode;
                var mi = new MenuItem { Header = PomodoroSource.ModeLabel(captured) };
                mi.Click += (s, e) =>
                {
                    bool hasProgress = p.IsRunning || p.GetRemaining().TotalSeconds < p.GetModeTotalSeconds();
                    if (hasProgress)
                    {
                        var result = MessageBox.Show(
                            Framework.Lang.T("nativePanel.switchModeResetConfirm"),
                            Framework.Lang.T("common.confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                        if (result != MessageBoxResult.Yes) return;
                    }
                    _ = svc.SetModeAsync(captured);
                    CardCtx.ConfigManager?.Save();
                };
                menu.Items.Add(mi);
            }

            menu.Items.Add(new Separator());
            var resetMi = new MenuItem { Header = Framework.Lang.T("common.reset") };
            resetMi.Click += (s, e) =>
            {
                _ = svc.ResetAsync();
                CardCtx.ConfigManager?.Save();
            };
            menu.Items.Add(resetMi);

            menu.PlacementTarget = anchor;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
    }
}