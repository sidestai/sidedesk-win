using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// NotificationCenterViewModel 单测（[UI-2] #72 Stage 4b）：通知中心迁 MVVM 后的行为契约。
/// <para>
/// 改造前这段逻辑与 354 行 WPF 代码搅在一起，只能靠手点验证；现在取数、已读回传、
/// 清空、动作执行、变更订阅**全部经构造参数注入替身**，故完全脱离 WPF、通知服务与网络。
/// 测试宿主无语言词典，<c>Lang.T</c> 回退返回键本身 —— 断言因此走结构与标志，不依赖具体译文。
/// </para>
/// </summary>
public class NotificationCenterViewModelTests
{
    private static NotificationPayload MakeNotification(
        string id = "n1", string title = "标题", string? body = null, bool read = false,
        List<NotificationAction>? buttons = null, NotificationAction? clickMain = null,
        DateTime? timestamp = null)
        => new()
        {
            Id = id,
            Title = title,
            Body = body,
            Timestamp = timestamp ?? DateTime.Now,
            IsRead = read,
            Buttons = buttons,
            ClickMain = clickMain,
        };

    private static NotificationAction MakeAction(string type = "open_url", string? label = null)
        => new() { Type = type, Label = label };

    /// <summary>外部依赖替身：把 VM 的六个注入点全换成可断言的记录器</summary>
    private sealed class Spy
    {
        public List<NotificationPayload> History { get; } = new();
        public List<NotificationPayload> MarkedRead { get; } = new();
        public List<NotificationAction> Executed { get; } = new();
        public int ClearCount { get; private set; }
        public int SubscribeCount { get; private set; }
        public int UnsubscribeCount { get; private set; }
        public Action? ChangedHandler { get; private set; }

        /// <summary>动作执行替身；为 null 时只记录不做事</summary>
        public Func<NotificationAction, NotificationPayload?, Task>? ActionOverride { get; set; }

        public NotificationCenterViewModel Build() => new(
            () => History,
            () => ClearCount++,
            n => MarkedRead.Add(n),
            (action, context) => ActionOverride is null ? Record(action) : ActionOverride(action, context),
            h => { ChangedHandler = h; SubscribeCount++; },
            _ => { UnsubscribeCount++; ChangedHandler = null; },
            action => action()); // 派发替身：直接同步执行，测试里无 UI 线程

        /// <summary>模拟通知服务的历史变更事件（跨线程真实场景下由 dispatch 切回 UI 线程）</summary>
        public void RaiseChanged() => ChangedHandler?.Invoke();

        private Task Record(NotificationAction action)
        {
            Executed.Add(action);
            return Task.CompletedTask;
        }
    }

    // ===== 列表构建 =====

    [Fact]
    public void 刷新_按历史顺序建条目_并回报空态()
    {
        var spy = new Spy();
        var vm = spy.Build();
        Assert.True(vm.IsEmpty);

        spy.History.Add(MakeNotification("n1"));
        spy.History.Add(MakeNotification("n2"));
        vm.Refresh();

        Assert.False(vm.IsEmpty);
        Assert.Equal(new[] { "n1", "n2" }, vm.Items.Select(i => i.Id));
    }

    [Fact]
    public void 刷新_清空后回到空态()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification());
        var vm = spy.Build();
        vm.Refresh();
        Assert.False(vm.IsEmpty);

        spy.History.Clear();
        vm.Refresh();

        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void 刷新_保留已展开条目的展开态()
    {
        var spy = new Spy();
        var payload = MakeNotification("n1", body: "正文");
        spy.History.Add(payload);
        var vm = spy.Build();
        vm.Refresh();

        // 展开一条（改造前用 _expandedIds 记录，重建后据此恢复）
        vm.ActivateItemCommand.Execute(vm.Items[0]);
        Assert.True(vm.Items[0].IsExpanded);

        vm.Refresh();

        Assert.Single(vm.Items);
        Assert.True(vm.Items[0].IsExpanded);
    }

    // ===== 条目语义 =====

    [Fact]
    public void 条目_未读标志与时间文本来自载荷()
    {
        var spy = new Spy();
        // 时间取当下：未读判据要求在一个月内，写死日期会随日历漂移
        var stamp = DateTime.Now;
        spy.History.Add(MakeNotification("n1", read: false, timestamp: stamp));
        spy.History.Add(MakeNotification("n2", read: true, timestamp: stamp));
        var vm = spy.Build();
        vm.Refresh();

        Assert.True(vm.Items[0].IsUnread);
        Assert.False(vm.Items[1].IsUnread);
        Assert.Equal(stamp.ToString("MM-dd HH:mm"), vm.Items[0].TimeText);
    }

    [Fact]
    public void 条目_超一个月的陈旧未读不亮红点()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification(read: false, timestamp: DateTime.Now.AddDays(-40)));
        var vm = spy.Build();
        vm.Refresh();

        Assert.False(vm.Items[0].IsUnread);
    }

    [Fact]
    public void 条目_有正文或按钮即可展开_否则看标题是否溢出()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification("body", body: "正文"));
        spy.History.Add(MakeNotification("buttons", buttons: new List<NotificationAction> { MakeAction() }));
        spy.History.Add(MakeNotification("plain"));
        var vm = spy.Build();
        vm.Refresh();

        Assert.True(vm.Items[0].IsExpandable);
        Assert.True(vm.Items[1].IsExpandable);
        // 无正文无按钮：默认不可展开，待视图量出标题放不下才翻转（信息类通知整段文案在 Title）
        Assert.False(vm.Items[2].IsExpandable);

        vm.Items[2].UpdateTitleOverflow(true);
        Assert.True(vm.Items[2].IsExpandable);
    }

    [Fact]
    public void 条目_正文与按钮文案的回落规则()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification(body: null, buttons: new List<NotificationAction>
        {
            MakeAction("open_url", label: "打开"),
            MakeAction("dismiss"),   // 无 label：回落动作类型名
        }));
        var vm = spy.Build();
        vm.Refresh();

        var item = vm.Items[0];
        Assert.Null(item.Body);
        Assert.False(item.HasBody);
        Assert.True(item.HasButtons);
        Assert.Equal("打开", item.Buttons[0].Label);
        Assert.Equal("dismiss", item.Buttons[1].Label);
    }

    // ===== 点击条目 =====

    [Fact]
    public async Task 点击条目_可展开时切换展开并标已读()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification(body: "正文"));
        var vm = spy.Build();
        vm.Refresh();
        var item = vm.Items[0];

        await vm.ActivateItemAsync(item);

        Assert.True(item.IsExpanded);
        Assert.Single(spy.MarkedRead);

        await vm.ActivateItemAsync(item);

        Assert.False(item.IsExpanded);
        Assert.Equal(2, spy.MarkedRead.Count);
    }

    [Fact]
    public async Task 点击条目_不可展开时只标已读()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification());
        var vm = spy.Build();
        vm.Refresh();

        await vm.ActivateItemAsync(vm.Items[0]);

        Assert.False(vm.Items[0].IsExpanded);
        Assert.Single(spy.MarkedRead);
    }

    [Fact]
    public async Task 点击条目_执行clickMain并带上自身上下文()
    {
        var spy = new Spy();
        var clickMain = MakeAction("open_settings");
        spy.History.Add(MakeNotification(clickMain: clickMain));
        var vm = spy.Build();
        vm.Refresh();

        await vm.ActivateItemAsync(vm.Items[0]);

        Assert.Same(clickMain, Assert.Single(spy.Executed));
    }

    [Fact]
    public async Task 点击条目_无clickMain时不执行动作()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification());
        var vm = spy.Build();
        vm.Refresh();

        await vm.ActivateItemAsync(vm.Items[0]);

        Assert.Empty(spy.Executed);
    }

    [Fact]
    public async Task 点击条目_动作抛异常被吞掉不冒泡()
    {
        var spy = new Spy { ActionOverride = (_, _) => throw new InvalidOperationException("boom") };
        spy.History.Add(MakeNotification(clickMain: MakeAction("run_command")));
        var vm = spy.Build();
        vm.Refresh();

        // 不抛：改造前靠 NotificationActionService 内部兜底，迁移后 VM 自己也要保证
        await vm.ActivateItemAsync(vm.Items[0]);

        Assert.Single(spy.MarkedRead); // 已读标记在动作之前，不受失败影响
    }

    [Fact]
    public async Task 点击条目_空参数直接返回()
    {
        var spy = new Spy();
        var vm = spy.Build();

        await vm.ActivateItemAsync(null);
        await vm.RunActionAsync(null);

        Assert.Empty(spy.MarkedRead);
        Assert.Empty(spy.Executed);
    }

    // ===== 动作按钮 =====

    [Fact]
    public async Task 点击动作按钮_标已读并执行该按钮的动作()
    {
        var spy = new Spy();
        var button = MakeAction("snooze", label: "稍后提醒");
        spy.History.Add(MakeNotification(buttons: new List<NotificationAction> { button }));
        var vm = spy.Build();
        vm.Refresh();

        await vm.RunActionAsync(vm.Items[0].Buttons[0]);

        Assert.Same(button, Assert.Single(spy.Executed));
        Assert.Same(spy.History[0], Assert.Single(spy.MarkedRead));
    }

    [Fact]
    public void 动作命令_从命令入口传入按钮VM()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification(buttons: new List<NotificationAction> { MakeAction("dismiss") }));
        var vm = spy.Build();
        vm.Refresh();

        vm.RunActionCommand.Execute(vm.Items[0].Buttons[0]);

        Assert.Single(spy.Executed);
    }

    // ===== 清空 / 变更订阅 =====

    [Fact]
    public void 清空命令_清本地与服务端并刷新空态()
    {
        var spy = new Spy();
        spy.History.Add(MakeNotification());
        var vm = spy.Build();
        vm.Refresh();

        spy.History.Clear();      // 真实清空动作会把历史一并清掉
        vm.ClearAllCommand.Execute(null);

        Assert.Equal(1, spy.ClearCount);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public void 构造即订阅_历史变更经派发触发刷新()
    {
        var spy = new Spy();
        var vm = spy.Build();
        Assert.Equal(1, spy.SubscribeCount);

        spy.History.Add(MakeNotification("n1"));
        spy.RaiseChanged();

        Assert.Single(vm.Items);
        Assert.Equal("n1", vm.Items[0].Id);
    }

    [Fact]
    public void Dispose_退订且幂等()
    {
        var spy = new Spy();
        var vm = spy.Build();

        vm.Dispose();
        vm.Dispose();

        Assert.Equal(1, spy.UnsubscribeCount);

        // 退订后再变更不应再刷新（避免已关窗口被事件拽住无法回收）
        spy.History.Add(MakeNotification());
        spy.RaiseChanged();
        Assert.Empty(vm.Items);
    }
}
