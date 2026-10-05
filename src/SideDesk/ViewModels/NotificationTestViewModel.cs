using System;
using System.Collections.Generic;
using System.Windows.Input;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-开发者页「通知系统测试面板」的 ViewModel：每种通知形态一个演示载荷。
/// <para>
/// 整改前这块面板由 <c>SettingsWindow</c> 命令式构建（约 200 行 <c>new Button</c> +
/// 元组数组 <c>(string, Action)[]</c>），且零测试覆盖；现在按钮在
/// <c>Controls/NotificationTestPanel.xaml</c> 声明，载荷构造在本类。
/// </para>
/// <para>
/// 发送与进度更新走构造注入，单测因此可脱离 WPF 与 <see cref="NotificationService"/>
/// 断言每条演示通知的载荷内容（标题、模式、优先级、动作按钮等）。
/// </para>
/// </summary>
public sealed class NotificationTestViewModel : ViewModelBase
{
    private readonly Action<NotificationPayload> _enqueue;
    private readonly Action<string, int?, string?> _updateProgress;
    private readonly Func<TimeSpan, Action, IDisposable> _ticker;

    /// <param name="enqueue">发送通道；默认进 <see cref="NotificationService"/></param>
    /// <param name="updateProgress">进度更新通道（组 ID, 进度, 正文）；默认进 <see cref="NotificationService"/></param>
    /// <param name="tickerFactory">定时器工厂（间隔, 每次回调）→ 停止句柄；默认 WPF DispatcherTimer，单测注入同步替身</param>
    public NotificationTestViewModel(
        Action<NotificationPayload>? enqueue = null,
        Action<string, int?, string?>? updateProgress = null,
        Func<TimeSpan, Action, IDisposable>? tickerFactory = null)
    {
        _enqueue = enqueue ?? (payload => Composition.AppContainer.Resolve<NotificationService>().Enqueue(payload));
        _updateProgress = updateProgress ?? ((groupId, progress, body) =>
            Composition.AppContainer.Resolve<NotificationService>().UpdateProgress(groupId, progress, body));
        _ticker = tickerFactory ?? DispatcherTicker;

        SendCommand = new RelayCommand(parameter => Send(parameter as string ?? ""));
    }

    /// <summary>发送一条演示通知；参数是 XAML 按钮的 <c>CommandParameter</c>（未知 ID 忽略，不误发）</summary>
    public ICommand SendCommand { get; }

    /// <summary>
    /// 按演示 ID 构造并发送通知。ID 与面板按钮一一对应（显示模式 / 时效优先级 / 外观 / 动作按钮 / 点击主体）。
    /// </summary>
    public void Send(string id)
    {
        switch (id)
        {
            // ===== 显示模式 =====
            case "banner":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.bannerNotification");
                    n.Body = Lang.T("settings.demoBannerText");
                });
                break;

            case "alert":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.importantReminder");
                    n.Body = Lang.T("settings.demoPopupText");
                    n.DisplayMode = NotificationDisplayMode.Alert;
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("open_url", Lang.T("common.viewDetails"), ("url", "https://www.baidu.com")),
                        Act("dismiss", Lang.T("common.close")),
                    };
                });
                break;

            case "silent":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.silentNotification");
                    n.Body = Lang.T("settings.silentNotificationHint");
                    n.DisplayMode = NotificationDisplayMode.Silent;
                });
                break;

            // ===== 时效与优先级 =====
            case "persistent":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.persistentNotification");
                    n.Body = Lang.T("settings.persistentNotificationHint");
                    n.Timeout = 0;
                });
                break;

            case "critical":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.urgentNotification");
                    n.Body = Lang.T("settings.priorityCriticalPlaysA");
                    n.Priority = NotificationPriority.Critical;
                    n.Sound = true;
                });
                break;

            case "low":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.lowPriorityNotification");
                    n.Body = Lang.T("settings.lowPriorityHint");
                    n.Priority = NotificationPriority.Low;
                });
                break;

            case "burst":
                SendBurst();
                break;

            // ===== 外观 =====
            case "custom_color":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.customColors");
                    n.Body = Lang.T("settings.colorCustomHint");
                    n.BackgroundColor = "#1a1a2e";
                    n.TextColor = "#e94560";
                });
                break;

            case "large_image":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.largeImageNotification");
                    n.Body = Lang.T("settings.showAnImageAt");
                    n.LargeImage = "https://picsum.photos/400/160";
                });
                break;

            case "progress":
                SendProgress();
                break;

            // ===== 动作按钮（按钮标签即协议里的动作类型，故不翻译）=====
            case "act_open_url":
                Enqueue(n =>
                {
                    n.Title = Lang.T("notification.openWebPage");
                    n.Body = Lang.T("settings.demoOpenBaiduButton");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("open_url", Lang.T("settings.openBaiduLabel"), ("url", "https://www.baidu.com")),
                    };
                });
                break;

            case "act_open_webview":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.embeddedWebWindow");
                    n.Body = Lang.T("settings.notifyActionOpenBaidu");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("open_webview", Lang.T("settings.openWebWindowLabel"),
                            ("url", "https://www.baidu.com"), ("title", Lang.T("common.web"))),
                    };
                });
                break;

            case "act_open_settings":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.openSettings");
                    n.Body = Lang.T("settings.notifyActionOpenAppearance");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("open_settings", Lang.T("settings.goToSettingsLabel"), ("tab", "appearance")),
                    };
                });
                break;

            case "act_open_file":
                Enqueue(n =>
                {
                    n.Title = Lang.T("notification.openFile");
                    n.Body = Lang.T("settings.notifyActionOpenNotepad");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("open_file", Lang.T("settings.openNotepadLabel"), ("filePath", "notepad.exe")),
                    };
                });
                break;

            case "act_show_file_location":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.locateFile");
                    n.Body = Lang.T("settings.showInExplorer");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("show_file_location", Lang.T("common.locate"),
                            ("filePath", AppDomain.CurrentDomain.BaseDirectory + "SideDesk.exe")),
                    };
                });
                break;

            case "act_show_messagebox":
                Enqueue(n =>
                {
                    n.Title = Lang.T("common.messageBox");
                    n.Body = Lang.T("settings.notifyActionCustomButtons");
                    var subButtons = new JArray
                    {
                        new JObject { ["label"] = Lang.T("common.alright"), ["type"] = "dismiss" },
                        new JObject { ["label"] = Lang.T("common.cancel"), ["type"] = "dismiss" },
                    };
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("show_messagebox", Lang.T("settings.showMessageBoxLabel"),
                            ("message", Lang.T("settings.notificationTriggeredMessageBox")), ("buttons", subButtons)),
                    };
                });
                break;

            case "act_run_command":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.runCommand");
                    n.Body = Lang.T("settings.runACommandIn");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("run_command", Lang.T("common.run"),
                            ("command", "echo hello > %TEMP%\\notif_test.txt"), ("runInBackground", true)),
                    };
                });
                break;

            case "act_input_reply":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.quickReply");
                    n.Body = Lang.T("settings.notifyActionReply");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("input_reply", Lang.T("common.reply"),
                            ("placeholder", Lang.T("settings.demoReplyPlaceholder")), ("replyActionId", "test_reply")),
                    };
                });
                break;

            case "act_snooze":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.remindLater");
                    n.Body = Lang.T("settings.notifyActionRemindLater");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("snooze", Lang.T("settings.remindInOneMinute"), ("snoozeInterval", 1)),
                    };
                });
                break;

            case "act_dismiss":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.closable");
                    n.Body = Lang.T("settings.notifyActionDismiss");
                    n.Buttons = new List<NotificationAction>
                    {
                        Act("dismiss", Lang.T("common.gotIt")),
                    };
                });
                break;

            // ===== 点击主体 =====
            case "click_main":
                Enqueue(n =>
                {
                    n.Title = Lang.T("settings.demoOpenBaidu");
                    n.Body = Lang.T("settings.notificationClickBodyHint");
                    n.ClickMain = Act("open_url", null, ("url", "https://www.baidu.com"));
                });
                break;
        }
    }

    /// <summary>构造载荷并交给发送通道</summary>
    private void Enqueue(Action<NotificationPayload> configure)
    {
        var payload = new NotificationPayload();
        configure(payload);
        _enqueue(payload);
    }

    /// <summary>构造一个通知动作</summary>
    private static NotificationAction Act(string type, string? label, params (string Key, object Value)[] payload)
    {
        var action = new NotificationAction { Type = type, Label = label };
        if (payload.Length > 0)
        {
            action.Payload = new Dictionary<string, object>();
            foreach (var (key, value) in payload) action.Payload[key] = value;
        }
        return action;
    }

    /// <summary>连发 5 条通知，验证队列限流（最多同时 3 条）</summary>
    private void SendBurst()
    {
        for (int i = 1; i <= 5; i++)
        {
            int index = i; // 逐条立即入队，捕获副本免歧义
            Enqueue(n =>
            {
                n.Title = Lang.TF("settings.batchNotification", index);
                n.Body = Lang.TF("settings.itemVerifyingRateLimit", index);
            });
        }
    }

    /// <summary>发送一条常驻进度通知，并按 400ms 步进推进到 100%（到顶即停表）</summary>
    private void SendProgress()
    {
        string groupId = "test-progress-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        Enqueue(n =>
        {
            n.Title = Lang.T("settings.downloadingFiles");
            n.Body = "0%";
            n.GroupId = groupId;
            n.Progress = 0;
            n.Timeout = 0;
        });

        int progress = 0;
        bool stopped = false;
        IDisposable? ticker = null;
        // 同步替身可能在工厂返回前就回调，故先置 stopped 守卫再拿句柄
        ticker = _ticker(TimeSpan.FromMilliseconds(400), () =>
        {
            if (stopped) return;
            progress += 10;
            if (progress > 100)
            {
                stopped = true;
                ticker?.Dispose();
                return;
            }
            _updateProgress(groupId, progress,
                progress >= 100 ? Lang.T("settings.downloadCompleteEmoji") : $"{progress}%");
            if (progress >= 100)
            {
                stopped = true;
                ticker?.Dispose();
            }
        });
    }

    /// <summary>默认计时器：WPF DispatcherTimer（演示进度条要在 UI 线程上更新）</summary>
    private static IDisposable DispatcherTicker(TimeSpan interval, Action tick)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) => tick();
        timer.Start();
        return new DispatcherTimerHandle(timer);
    }

    private sealed class DispatcherTimerHandle(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
