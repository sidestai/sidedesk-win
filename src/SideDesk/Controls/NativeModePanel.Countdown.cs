// 本文件全部为倒计时编辑/详情弹窗（Show 即弃）：取色快照有意为之，不随换肤刷新（#368 批 A 豁免口径）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SideDesk.Models;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls
{
    /// <summary>
    /// 「倒计时器」卡片的宿主侧：每秒 tick、到期判定与提醒（闪烁 / 弹窗 / 休眠 / 关机）、
    /// 启动与暂停的结算落库、三个对话框（添加 / 编辑 / 到期弹窗）、删除与闪烁窗口。
    /// **卡片视觉在自绘节点 CountdownBoardNode 里**（见 ADR-0017 第十四批节）。
    /// </summary>
    public partial class NativeModePanel
    {
        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

        /// <summary>倒计时每秒刷新</summary>
        private void StartCountdownTick(CountdownItem cd, TextBlock timeDisplay, PanelItem panelItem, Button toggleBtn, FrameworkElement card)
        {
            var dt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            dt.Tick += (s, e) =>
            {
                if (!cd.IsRunning || cd.StartTime == null)
                {
                    dt.Stop();
                    return;
                }

                var remaining = cd.GetRemaining();
                timeDisplay.Text = CountdownBoardNode.FormatCountdown(remaining);

                if (remaining.TotalSeconds <= 0)
                {
                    // 到期
                    dt.Stop();
                    cd.IsRunning = false;
                    cd.StartTime = null;
                    cd.RemainingSeconds = 0;
                    cd.IsFinished = true;
                    CardCtx.ConfigManager?.Save();

                    CountdownBoardNode.MarkFinished(toggleBtn, timeDisplay);

                    ExecuteCountdownReminder(cd);
                }
            };
            dt.Start();

            // 控件卸载时停止，避免定时器泄漏
            card.Unloaded += (s, e) => dt.Stop();
        }

        /// <summary>执行到时提醒：闪烁 / 弹窗 / 休眠 / 关机</summary>
        private void ExecuteCountdownReminder(CountdownItem cd)
        {
            if (cd.RemindFlash)
                FlashMainWindow();

            if (cd.RemindPopup)
                ShowCountdownPopup(cd);

            switch (cd.RemindAction)
            {
                case "Hibernate":
                    SetSuspendState(true, false, false);
                    break;
                case "Shutdown":
                    // 30 秒后关机，给用户取消的机会
                    try { Process.Start(new ProcessStartInfo("shutdown", "/s /t 30") { UseShellExecute = false, CreateNoWindow = true }); } catch { }
                    break;
            }
        }

        /// <summary>闪烁主窗口（透明度交替闪烁 6 次）</summary>
        private void FlashMainWindow()
        {
            var win = CardCtx.MainWindow ?? Window.GetWindow(this);
            if (win == null) return;

            int count = 0;
            var flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            flashTimer.Tick += (s, e) =>
            {
                count++;
                win.Opacity = count % 2 == 1 ? 0.35 : 1.0;
                if (count >= 12)
                {
                    win.Opacity = 1.0;
                    flashTimer.Stop();
                }
            };
            flashTimer.Start();
        }

        /// <summary>弹出倒计时到期提示窗口</summary>
        private void ShowCountdownPopup(CountdownItem cd)
        {
            var owner = CardCtx.MainWindow ?? Window.GetWindow(this);
            var popup = new Window
            {
                Title = Framework.Lang.T("nativePanel.countdownEnded"),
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
                Text = Framework.Lang.T("nativePanel.timeSUp"),
                FontSize = FS(18),
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("BrushTextMain"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            });
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.countdownHasEnded", cd.Name),
                FontSize = FS(13),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                HorizontalAlignment = HorizontalAlignment.Center,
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

        // ==================== 添加 / 编辑对话框 ====================

        /// <summary>添加倒计时对话框：名称 + 时/分 + 提醒方式</summary>
        private void ShowAddCountdownDialog(PanelItem panelItem)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.addCountdown"),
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

            // 名称
            root.Children.Add(MakeLabel(Framework.Lang.T("common.name")));
            var nameBox = new TextBox { Text = "", Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(nameBox);

            // 时长：小时 + 分钟
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.countdownDuration")));
            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var hourBox = new TextBox { Text = "0", Width = 50, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            timeRow.Children.Add(hourBox);
            timeRow.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.hoursUnit"), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("BrushTextMain") });
            var minBox = new TextBox { Text = "5", Width = 50, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            timeRow.Children.Add(minBox);
            timeRow.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.minutesUnit"), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("BrushTextMain") });
            root.Children.Add(timeRow);

            // 提醒方式
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.remindWhenDue")));
            var flashChk = new CheckBox { Content = Framework.Lang.T("common.flashWindow"), IsChecked = true, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(flashChk);
            var popupChk = new CheckBox { Content = Framework.Lang.T("common.popupAlertWindow"), IsChecked = true, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(popupChk);

            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.actionWhenDue")));
            var actionCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 16), Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle") };
            actionCombo.Items.Add(Framework.Lang.T("common.none"));
            actionCombo.Items.Add(Framework.Lang.T("nativePanel.hibernate"));
            actionCombo.Items.Add(Framework.Lang.T("nativePanel.shutDownIn30"));
            actionCombo.SelectedIndex = 0;
            root.Children.Add(actionCombo);

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                if (!int.TryParse(hourBox.Text, out int hours) || hours < 0) hours = 0;
                if (!int.TryParse(minBox.Text, out int minutes) || minutes < 0) minutes = 0;
                int totalSeconds = hours * 3600 + minutes * 60;
                if (totalSeconds <= 0)
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.durationMustBePositive"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var cd = new CountdownItem
                {
                    Name = string.IsNullOrWhiteSpace(nameBox.Text) ? Framework.Lang.T("nativePanel.newCountdown") : nameBox.Text.Trim(),
                    TotalSeconds = totalSeconds,
                    RemainingSeconds = totalSeconds,
                    RemindFlash = flashChk.IsChecked ?? true,
                    RemindPopup = popupChk.IsChecked ?? true,
                    RemindAction = actionCombo.SelectedIndex switch { 1 => "Hibernate", 2 => "Shutdown", _ => "None" }
                };
                panelItem.CountdownItems ??= new List<CountdownItem>();
                panelItem.CountdownItems.Add(cd);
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

        /// <summary>编辑倒计时对话框</summary>
        private void ShowCountdownEditDialog(CountdownItem cd, PanelItem panelItem)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editCountdown"),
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

            // 名称
            root.Children.Add(MakeLabel(Framework.Lang.T("common.name")));
            var nameBox = new TextBox { Text = cd.Name, Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(nameBox);

            // 时长
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.countdownDuration")));
            var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var hourBox = new TextBox { Text = (cd.TotalSeconds / 3600).ToString(), Width = 50, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            timeRow.Children.Add(hourBox);
            timeRow.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.hoursUnit"), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("BrushTextMain") });
            var minBox = new TextBox { Text = ((cd.TotalSeconds % 3600) / 60).ToString(), Width = 50, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            timeRow.Children.Add(minBox);
            timeRow.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.minutesUnit"), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("BrushTextMain") });
            root.Children.Add(timeRow);

            // 提醒方式
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.remindWhenDue")));
            var flashChk = new CheckBox { Content = Framework.Lang.T("common.flashWindow"), IsChecked = cd.RemindFlash, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(flashChk);
            var popupChk = new CheckBox { Content = Framework.Lang.T("common.popupAlertWindow"), IsChecked = cd.RemindPopup, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 6) };
            root.Children.Add(popupChk);

            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.actionWhenDue")));
            var actionCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 16), Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle") };
            actionCombo.Items.Add(Framework.Lang.T("common.none"));
            actionCombo.Items.Add(Framework.Lang.T("nativePanel.hibernate"));
            actionCombo.Items.Add(Framework.Lang.T("nativePanel.shutDownIn30"));
            actionCombo.SelectedIndex = cd.RemindAction switch { "Hibernate" => 1, "Shutdown" => 2, _ => 0 };
            root.Children.Add(actionCombo);

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                if (!int.TryParse(hourBox.Text, out int hours) || hours < 0) hours = 0;
                if (!int.TryParse(minBox.Text, out int minutes) || minutes < 0) minutes = 0;
                int totalSeconds = hours * 3600 + minutes * 60;
                if (totalSeconds <= 0)
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.durationMustBePositive"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                bool durationChanged = totalSeconds != cd.TotalSeconds;
                cd.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? Framework.Lang.T("nativePanel.newCountdown") : nameBox.Text.Trim();
                cd.TotalSeconds = totalSeconds;
                if (durationChanged)
                {
                    // 时长变更：重置进度
                    cd.RemainingSeconds = totalSeconds;
                    cd.IsRunning = false;
                    cd.StartTime = null;
                    cd.IsFinished = false;
                }
                cd.RemindFlash = flashChk.IsChecked ?? true;
                cd.RemindPopup = popupChk.IsChecked ?? true;
                cd.RemindAction = actionCombo.SelectedIndex switch { 1 => "Hibernate", 2 => "Shutdown", _ => "None" };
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

        // ==================== 工具方法 ====================

        /// <summary>删除倒计时项；卡片为空时询问是否删除整个卡片</summary>
        private void DeleteCountdown(CountdownItem cd, PanelItem panelItem)
        {
            if (panelItem.CountdownItems == null) return;
            if (!panelItem.CountdownItems.Remove(cd)) return;
            CardCtx.ConfigManager?.Save();

            if (panelItem.CountdownItems.Count == 0)
            {
                var result = MessageBox.Show(
                    Framework.Lang.T("nativePanel.deleteEmptyCountdownModuleConfirm"),
                    Framework.Lang.T("common.confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result == MessageBoxResult.Yes && CardCtx.CurrentConfig != null)
                {
                    CardCtx.CurrentConfig.Panels.Remove(panelItem);
                    CardCtx.ConfigManager?.Save();
                }
            }
            RenderPanels();
        }

    }
}
