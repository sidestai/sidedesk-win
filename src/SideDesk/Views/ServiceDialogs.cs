using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.UI.Yaml;

namespace SideDesk.Views;

/// <summary>
/// Service 层 UI 对话框构建器：承载 NotificationActionService / AdvancedActionService
/// 原先内嵌在 Service 中的弹窗与输入框构建逻辑，由 AppBootstrap.WireUiCallbacks 注入回调。
/// 主题外观一律经 <see cref="UiTokens"/> 语义名取值，保持新文件主题耦合额度为 0。
/// </summary>
internal static class ServiceDialogs
{
    /// <summary>打开 WebView 窗口（url, title）</summary>
    internal static void ShowWebView(string url, string title)
    {
        new Windows.WebViewWindow(url, title).Show();
    }

    /// <summary>简单消息框</summary>
    internal static void ShowMessage(string message, string title)
    {
        ThemedMessageBox.Show(null, message, title);
    }

    /// <summary>带自定义按钮的消息框（按钮点击后递归执行对应 action）</summary>
    internal static void ShowCustomMessage(
        string title, string message,
        List<NotificationAction> buttons, NotificationPayload? context,
        Func<NotificationAction, NotificationPayload?, Task> executeAsync)
    {
        if (buttons.Count == 0)
        {
            ThemedMessageBox.Show(null, message, title);
            return;
        }

        var dialog = new Window
        {
            Title = title,
            Width = 360,
            MinHeight = 150,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,   // 通知类不抢焦（#474：与 BubbleWindow/FloatingContext 同口径）
            Topmost = true
        };
        // Topmost 生命周期（#474）：展示期置顶保证可见；失活即撤——不再压用户切去的窗口，
        // 重新激活再置顶。替代此前「压一切窗口且无还原」的静态置顶。
        dialog.Deactivated += (s, e) => dialog.Topmost = false;
        dialog.Activated += (s, e) => dialog.Topmost = true;

        var root = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = Services.ThemeTokens.Radius(10)
        };
        UiTokens.SetBrush(root, Border.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(root, Border.BorderBrushProperty, "border");

        var stack = new StackPanel { Margin = new Thickness(20) };

        var titleBlock = new Emoji.Wpf.TextBlock
        {
            Text = title,
            FontSize = UiTokens.Font("bodyPlus", 14),
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 12)
        };
        UiTokens.SetBrush(titleBlock, TextBlock.ForegroundProperty, "text.main");
        stack.Children.Add(titleBlock);

        var msgBlock = new Emoji.Wpf.TextBlock
        {
            Text = message,
            FontSize = UiTokens.Font("body", 12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 20)
        };
        UiTokens.SetBrush(msgBlock, TextBlock.ForegroundProperty, "text.main");
        stack.Children.Add(msgBlock);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        foreach (var sub in buttons)
        {
            var btn = new Button
            {
                Content = sub.Label ?? sub.Type,
                MinWidth = 70,
                MinHeight = 28,
                Margin = new Thickness(8, 0, 0, 0),
                Style = UiTokens.Style("button.standard")
            };
            var capturedAction = sub;
            btn.Click += async (s, e) =>
            {
                dialog.Close();
                await executeAsync(capturedAction, context);
            };
            btnPanel.Children.Add(btn);
        }

        stack.Children.Add(btnPanel);
        root.Child = stack;
        dialog.Content = root;
        root.MouseLeftButtonDown += (s, e) => { try { dialog.DragMove(); } catch { } };
        dialog.Show();
    }

    /// <summary>快速输入框回复（发送后回调 replyHandler）</summary>
    internal static void ShowInputReplyDialog(
        string? contextTitle, string placeholder,
        Action<string> onSend)
    {
        var dialog = new Window
        {
            Title = Framework.Lang.T("settings.quickReply"),
            Width = 320,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,   // 通知类不抢焦（#474：与 BubbleWindow/FloatingContext 同口径）
            Topmost = true
        };
        // Topmost 生命周期（#474）：展示期置顶保证可见；失活即撤——不再压用户切去的窗口，
        // 重新激活再置顶。替代此前「压一切窗口且无还原」的静态置顶。
        dialog.Deactivated += (s, e) => dialog.Topmost = false;
        dialog.Activated += (s, e) => dialog.Topmost = true;

        var root = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = Services.ThemeTokens.Radius(10)
        };
        UiTokens.SetBrush(root, Border.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(root, Border.BorderBrushProperty, "border");

        var stack = new StackPanel { Margin = new Thickness(16) };

        if (!string.IsNullOrEmpty(contextTitle))
        {
            var ctxBlock = new Emoji.Wpf.TextBlock
            {
                Text = contextTitle,
                FontSize = UiTokens.Font("body", 12),
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 10)
            };
            UiTokens.SetBrush(ctxBlock, TextBlock.ForegroundProperty, "text.main");
            stack.Children.Add(ctxBlock);
        }

        var inputBox = new TextBox
        {
            FontSize = UiTokens.Font("body", 12),
            Padding = new Thickness(8, 6, 8, 6)
        };
        UiTokens.SetBrush(inputBox, TextBox.BackgroundProperty, "bg.input");
        UiTokens.SetBrush(inputBox, TextBox.ForegroundProperty, "text.main");
        UiTokens.SetBrush(inputBox, TextBox.BorderBrushProperty, "border");
        inputBox.ToolTip = placeholder;
        stack.Children.Add(inputBox);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var sendBtn = new Button
        {
            Content = Framework.Lang.T("common.send"),
            MinWidth = 60,
            MinHeight = 26,
            IsDefault = true,
            Style = UiTokens.Style("button.primary")
        };

        void DoSend()
        {
            var text = inputBox.Text.Trim();
            if (string.IsNullOrEmpty(text)) return;
            dialog.Close();
            onSend(text);
        }

        sendBtn.Click += (s, e) => DoSend();
        inputBox.KeyDown += (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) DoSend();
        };

        var cancelBtn = new Button
        {
            Content = Framework.Lang.T("common.cancel"),
            MinWidth = 60,
            MinHeight = 26,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
            Style = UiTokens.Style("button.standard")
        };
        cancelBtn.Click += (s, e) => dialog.Close();

        btnPanel.Children.Add(sendBtn);
        btnPanel.Children.Add(cancelBtn);
        stack.Children.Add(btnPanel);

        root.Child = stack;
        dialog.Content = root;
        root.MouseLeftButtonDown += (s, e) => { try { dialog.DragMove(); } catch { } };

        dialog.Show();
        inputBox.Focus();
    }

    /// <summary>搜索关键词输入小窗；取消返回 null</summary>
    internal static Task<string?> ShowSearchInputDialog()
    {
        var tcs = new TaskCompletionSource<string?>();

        var win = new Window
        {
            Title = Framework.Lang.T("common.search"),
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        UiTokens.SetBrush(win, Window.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(win, Window.ForegroundProperty, "text.main");
        win.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(win);

        var panel = new StackPanel { Margin = new Thickness(20) };
        var promptBlock = new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("advanced.searchInputPrompt"),
            FontWeight = FontWeights.Bold,
            FontSize = UiTokens.Font("subtitle", 14),
            Margin = new Thickness(0, 0, 0, 12)
        };
        UiTokens.SetBrush(promptBlock, TextBlock.ForegroundProperty, "text.main");
        panel.Children.Add(promptBlock);

        var inputBox = new TextBox
        {
            Style = UiTokens.Style("textBox.global")
        };
        panel.Children.Add(inputBox);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var okBtn = new Button
        {
            Content = Framework.Lang.T("common.ok"),
            Width = 75,
            Margin = new Thickness(0, 0, 10, 0),
            Style = UiTokens.Style("button.primary")
        };
        var cancelBtn = new Button
        {
            Content = Framework.Lang.T("common.cancel"),
            Width = 75,
            Style = UiTokens.Style("button.standard")
        };
        okBtn.Click += (s, e) => { tcs.TrySetResult(inputBox.Text.Trim()); win.Close(); };
        cancelBtn.Click += (s, e) => { tcs.TrySetResult(null); win.Close(); };
        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        panel.Children.Add(btnRow);

        win.Content = panel;
        win.Loaded += (s, e) => inputBox.Focus();
        win.Closed += (s, e) => tcs.TrySetResult(null);
        win.Show();
        inputBox.KeyDown += (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { tcs.TrySetResult(inputBox.Text.Trim()); win.Close(); }
        };

        return tcs.Task;
    }
}
