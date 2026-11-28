using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// NotificationTestViewModel 单测（[UI-2] #72 Stage 4d）：设置-开发者页「通知系统测试面板」的行为契约。
/// <para>
/// 整改前这块面板在 SettingsWindow 里命令式构建（约 200 行 new Button + 元组数组），零测试覆盖；
/// 现在每条演示通知的载荷构造在本类，发送与进度推进经构造参数注入替身，故完全脱离 WPF、
/// 通知服务与真实定时器。测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言因此
/// 比对「同一键的调用结果」，验证的是分支选择而非译文（译文由 check-i18n 门禁保障）。
/// </para>
/// </summary>
public class NotificationTestViewModelTests
{
    /// <summary>外部依赖替身：发送、进度更新、定时器三个注入点全换成可断言的记录器</summary>
    private sealed class Spy
    {
        public List<NotificationPayload> Sent { get; } = new();
        public List<(string GroupId, int? Progress, string? Body)> ProgressUpdates { get; } = new();
        public int TickStarts { get; private set; }
        public int TickStops { get; private set; }

        private Action? _onTick;

        public NotificationTestViewModel Build() => new(
            payload => Sent.Add(payload),
            (groupId, progress, body) => ProgressUpdates.Add((groupId, progress, body)),
            (_, tick) =>
            {
                TickStarts++;
                _onTick = tick;
                return new Handle(this);
            });

        /// <summary>手动推进定时器替身：每次调用等价于实际间隔到点一次</summary>
        public void Tick(int times = 1)
        {
            for (int i = 0; i < times; i++) _onTick?.Invoke();
        }

        private sealed class Handle(Spy spy) : IDisposable
        {
            public void Dispose()
            {
                spy._onTick = null;
                spy.TickStops++;
            }
        }
    }

    [Fact]
    public void SendCommand_横幅_只带标题与正文()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("banner");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal(Lang.T("settings.bannerNotification"), payload.Title);
        Assert.Equal(Lang.T("settings.demoBannerText"), payload.Body);
        Assert.Equal(NotificationDisplayMode.Banner, payload.DisplayMode);
        Assert.Null(payload.Buttons);
    }

    [Fact]
    public void SendCommand_弹窗_带查看详情与关闭两个动作()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("alert");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal(NotificationDisplayMode.Alert, payload.DisplayMode);
        var buttons = Assert.IsType<List<NotificationAction>>(payload.Buttons);
        Assert.Equal(2, buttons.Count);
        Assert.Equal("open_url", buttons[0].Type);
        Assert.Equal("https://www.baidu.com", buttons[0].Payload!["url"]);
        Assert.Equal("dismiss", buttons[1].Type);
    }

    [Fact]
    public void SendCommand_静默_标记静默模式()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("silent");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal(NotificationDisplayMode.Silent, payload.DisplayMode);
        Assert.Equal(Lang.T("settings.silentNotification"), payload.Title);
    }

    [Fact]
    public void SendCommand_常驻_超时为零()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("persistent");

        Assert.Equal(0, Assert.Single(spy.Sent).Timeout);
    }

    [Fact]
    public void SendCommand_高优先级_置Critical并响铃()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("critical");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal(NotificationPriority.Critical, payload.Priority);
        Assert.True(payload.Sound);
    }

    [Fact]
    public void SendCommand_低优先级_置Low且不响铃()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("low");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal(NotificationPriority.Low, payload.Priority);
        Assert.False(payload.Sound);
    }

    [Fact]
    public void SendCommand_连发_一次入队五条且序号递增()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("burst");

        Assert.Equal(5, spy.Sent.Count);
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(Lang.TF("settings.batchNotification", i + 1), spy.Sent[i].Title);
            Assert.Equal(Lang.TF("settings.itemVerifyingRateLimit", i + 1), spy.Sent[i].Body);
        }
    }

    [Fact]
    public void SendCommand_自定义配色_同时设背景与文字色()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("custom_color");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal("#1a1a2e", payload.BackgroundColor);
        Assert.Equal("#e94560", payload.TextColor);
    }

    [Fact]
    public void SendCommand_大图_设置图片地址()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("large_image");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal("https://picsum.photos/400/160", payload.LargeImage);
        Assert.Equal(Lang.T("settings.largeImageNotification"), payload.Title);
    }

    [Fact]
    public void SendCommand_未知ID_不误发()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("banner2");

        Assert.Empty(spy.Sent);
    }

    [Fact]
    public void SendCommand_参数为null_不误发()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute(null);

        Assert.Empty(spy.Sent);
    }

    [Theory]
    [InlineData("act_open_url", "open_url")]
    [InlineData("act_open_webview", "open_webview")]
    [InlineData("act_open_settings", "open_settings")]
    [InlineData("act_open_file", "open_file")]
    [InlineData("act_show_file_location", "show_file_location")]
    [InlineData("act_show_messagebox", "show_messagebox")]
    [InlineData("act_run_command", "run_command")]
    [InlineData("act_input_reply", "input_reply")]
    [InlineData("act_snooze", "snooze")]
    [InlineData("act_dismiss", "dismiss")]
    public void SendCommand_动作演示_产出对应类型的单个按钮(string id, string expectedType)
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute(id);

        var payload = Assert.Single(spy.Sent);
        Assert.False(string.IsNullOrEmpty(payload.Title));
        Assert.False(string.IsNullOrEmpty(payload.Body));
        Assert.Equal(expectedType, Assert.Single(Assert.IsType<List<NotificationAction>>(payload.Buttons)).Type);
    }

    [Fact]
    public void SendCommand_打开网页动作_带url载荷()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_open_url");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.Equal("https://www.baidu.com", action.Payload!["url"]);
        Assert.False(string.IsNullOrEmpty(action.Label));
    }

    [Fact]
    public void SendCommand_内嵌窗口动作_带url与标题()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_open_webview");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.Equal("https://www.baidu.com", action.Payload!["url"]);
        Assert.Equal(Lang.T("common.web"), action.Payload["title"]);
    }

    [Fact]
    public void SendCommand_打开设置动作_带页签()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_open_settings");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.Equal("appearance", action.Payload!["tab"]);
    }

    [Fact]
    public void SendCommand_打开文件动作_带文件路径()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_open_file");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.Equal("notepad.exe", action.Payload!["filePath"]);
    }

    [Fact]
    public void SendCommand_定位文件动作_路径指向程序目录()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_show_file_location");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        var path = Assert.IsType<string>(action.Payload!["filePath"]);
        Assert.StartsWith(AppDomain.CurrentDomain.BaseDirectory, path);
        Assert.EndsWith("SideDesk.exe", path);
    }

    [Fact]
    public void SendCommand_消息框动作_子按钮为协议JSON数组()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_show_messagebox");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.False(string.IsNullOrEmpty(Assert.IsType<string>(action.Payload!["message"])));
        var subButtons = Assert.IsType<JArray>(action.Payload["buttons"]);
        Assert.Equal(2, subButtons.Count);
        Assert.Equal("dismiss", (string?)subButtons[0]!["type"]);
    }

    [Fact]
    public void SendCommand_执行命令动作_声明后台运行()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_run_command");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.IsType<string>(action.Payload!["command"]);
        Assert.True((bool)action.Payload["runInBackground"]);
    }

    [Fact]
    public void SendCommand_快捷回复动作_带占位符与回复ID()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_input_reply");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.False(string.IsNullOrEmpty((string?)action.Payload!["placeholder"]));
        Assert.Equal("test_reply", action.Payload["replyActionId"]);
    }

    [Fact]
    public void SendCommand_稍后提醒动作_间隔一分钟()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("act_snooze");

        var action = Assert.Single(Assert.Single(spy.Sent).Buttons!);
        Assert.Equal(1, action.Payload!["snoozeInterval"]);
    }

    [Fact]
    public void SendCommand_点击主体_主体动作挂在ClickMain上()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("click_main");

        var payload = Assert.Single(spy.Sent);
        Assert.Null(payload.Buttons);
        var clickMain = Assert.IsType<NotificationAction>(payload.ClickMain);
        Assert.Equal("open_url", clickMain.Type);
        Assert.Equal("https://www.baidu.com", clickMain.Payload!["url"]);
    }

    [Fact]
    public void SendCommand_进度_起步为零且常驻()
    {
        var spy = new Spy();
        spy.Build().SendCommand.Execute("progress");

        var payload = Assert.Single(spy.Sent);
        Assert.Equal(0, payload.Progress);
        Assert.Equal(0, payload.Timeout);
        Assert.False(string.IsNullOrEmpty(payload.GroupId));
        Assert.Equal(1, spy.TickStarts);
    }

    [Fact]
    public void SendCommand_进度_每次到点加十并到顶停表()
    {
        var spy = new Spy();
        var vm = spy.Build();
        vm.SendCommand.Execute("progress");
        var groupId = Assert.Single(spy.Sent).GroupId;

        spy.Tick(9);
        Assert.Equal(9, spy.ProgressUpdates.Count);
        Assert.All(spy.ProgressUpdates, u => Assert.Equal(groupId, u.GroupId));
        Assert.Equal(10, spy.ProgressUpdates[0].Progress);
        Assert.Equal("10%", spy.ProgressUpdates[0].Body);
        Assert.Equal(90, spy.ProgressUpdates[^1].Progress);
        Assert.Equal("90%", spy.ProgressUpdates[^1].Body);
        Assert.Equal(0, spy.TickStops);

        spy.Tick(); // 第 10 次到点 → 100%
        Assert.Equal(10, spy.ProgressUpdates.Count);
        Assert.Equal(100, spy.ProgressUpdates[^1].Progress);
        Assert.Equal(Lang.T("settings.downloadCompleteEmoji"), spy.ProgressUpdates[^1].Body);
        Assert.Equal(1, spy.TickStops); // 到顶即停表

        spy.Tick(3); // 停表后再到点也不产出
        Assert.Equal(10, spy.ProgressUpdates.Count);
    }
}
