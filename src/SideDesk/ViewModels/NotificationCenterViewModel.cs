using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 通知中心窗口（[UI-2] #72 Stage 4b）的 ViewModel：把通知历史映射成可绑定条目 + 命令。
/// <para>
/// 改造前这里是 354 行命令式 code-behind：手工 <c>new TextBlock</c>、用事件闭包直取
/// <c>Composition.AppContainer.Resolve<NotificationService>()</c> / <c>Composition.AppContainer.Resolve<NotificationSyncService>()</c>。现在取数、
/// 已读回传、清空、动作执行、变更订阅**全部经构造参数注入**（默认指向真实单例），
/// 单测据此脱离 WPF、通知服务与网络。
/// </para>
/// </summary>
public sealed class NotificationCenterViewModel : ViewModelBase, IDisposable
{
    private readonly Func<IReadOnlyList<NotificationPayload>> _historyProvider;
    private readonly Action _clearAll;
    private readonly Action<NotificationPayload> _markRead;
    private readonly Func<NotificationAction, NotificationPayload?, Task> _executeAction;
    private readonly Action<Action> _subscribeChanged;
    private readonly Action<Action> _unsubscribeChanged;
    private readonly Action<Action> _dispatch;
    private readonly Action _onHistoryChanged;

    /// <summary>展开态通知 ID：列表重建后据此恢复（与改造前 _expandedIds 同义）</summary>
    private readonly HashSet<string> _expandedIds = new();

    private bool _isEmpty = true;
    private bool _disposed;

    /// <param name="historyProvider">取通知历史；默认 <c>Composition.AppContainer.Resolve<NotificationService>().History</c></param>
    /// <param name="clearAll">清空历史（本地 + 服务端）；默认两者同清，避免下次同步把已清条目拉回来</param>
    /// <param name="markRead">标记单条已读（本地 + 回传服务端）；默认 <c>Composition.AppContainer.Resolve<NotificationSyncService>().MarkRead</c></param>
    /// <param name="executeAction">执行通知动作；默认 <see cref="NotificationActionService.ExecuteAsync"/></param>
    /// <param name="subscribeChanged">订阅历史变更；默认挂 <c>Composition.AppContainer.Resolve<NotificationService>().HistoryChanged</c></param>
    /// <param name="unsubscribeChanged">退订历史变更；默认摘同一个事件</param>
    /// <param name="dispatch">把回调切回 UI 线程；默认走 <c>Application.Current.Dispatcher</c>（无 Application 时直接调用）</param>
    public NotificationCenterViewModel(
        Func<IReadOnlyList<NotificationPayload>>? historyProvider = null,
        Action? clearAll = null,
        Action<NotificationPayload>? markRead = null,
        Func<NotificationAction, NotificationPayload?, Task>? executeAction = null,
        Action<Action>? subscribeChanged = null,
        Action<Action>? unsubscribeChanged = null,
        Action<Action>? dispatch = null)
    {
        _historyProvider = historyProvider ?? (() => Composition.AppContainer.Resolve<NotificationService>().History);
        _clearAll = clearAll ?? DefaultClearAll;
        _markRead = markRead ?? (n => Composition.AppContainer.Resolve<NotificationSyncService>().MarkRead(n));
        _executeAction = executeAction ?? ((action, context) => NotificationActionService.ExecuteAsync(action, context));
        _subscribeChanged = subscribeChanged ?? (h => Composition.AppContainer.Resolve<NotificationService>().HistoryChanged += h);
        _unsubscribeChanged = unsubscribeChanged ?? (h => Composition.AppContainer.Resolve<NotificationService>().HistoryChanged -= h);
        _dispatch = dispatch ?? DefaultDispatch;

        _onHistoryChanged = () => _dispatch(Refresh);
        _subscribeChanged(_onHistoryChanged);

        ClearAllCommand = new RelayCommand(ClearAll);
        // 条目点击与动作按钮刻意不用 AsyncRelayCommand：它的执行期禁用会挡住后续点击，
        // 而原实现里每个条目/按钮各自独立发起（长命令不该冻结整个通知中心）。
        // 异步异常改由各方法内部兜底（见 ActivateItemAsync / RunActionAsync 的 catch）。
        ActivateItemCommand = new RelayCommand(p => _ = ActivateItemAsync(p as NotificationItemViewModel));
        RunActionCommand = new RelayCommand(p => _ = RunActionAsync(p as NotificationActionButtonViewModel));
    }

    /// <summary>通知中心条目（最新在前，与历史同序）</summary>
    public ObservableCollection<NotificationItemViewModel> Items { get; } = new();

    /// <summary>历史为空：视图据此显示占位文案</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>清空通知中心（本地 + 服务端）</summary>
    public ICommand ClearAllCommand { get; }

    /// <summary>点击条目空白区：可展开者切换展开态，然后标已读并执行 clickMain（参数：条目）</summary>
    public ICommand ActivateItemCommand { get; }

    /// <summary>点击条目内的动作按钮：标已读并执行该动作（参数：按钮）</summary>
    public ICommand RunActionCommand { get; }

    /// <summary>
    /// 按当前历史重建条目列表（窗口打开时、以及历史变更时各调一次）。
    /// 展开态按 ID 保留：重建后用户已展开的条目不会塌回去。
    /// </summary>
    public void Refresh()
    {
        // 复制一份再迭代：变更回调可能来自 WS 线程，原实现同样先复制
        var snapshot = _historyProvider().ToArray();

        Items.Clear();
        foreach (var payload in snapshot)
            Items.Add(new NotificationItemViewModel(payload) { IsExpanded = _expandedIds.Contains(payload.Id) });

        IsEmpty = snapshot.Length == 0;
    }

    /// <summary>点击条目空白区：切换展开 → 标已读 → 执行 clickMain（不可展开时只标已读）</summary>
    public async Task ActivateItemAsync(NotificationItemViewModel? item)
    {
        if (item is null) return;

        if (item.IsExpandable)
        {
            item.IsExpanded = !item.IsExpanded;
            if (item.IsExpanded) _expandedIds.Add(item.Id);
            else _expandedIds.Remove(item.Id);
        }

        _markRead(item.Payload);

        if (item.Payload.ClickMain is { } clickMain)
        {
            try
            {
                await _executeAction(clickMain, item.Payload);
            }
            catch (Exception ex)
            {
                RuntimeLog.Warn("ViewModel", $"notification center action failed: {ex.Message}");
            }
        }
    }

    /// <summary>点击条目内的动作按钮：标已读 → 执行该动作</summary>
    public async Task RunActionAsync(NotificationActionButtonViewModel? button)
    {
        if (button is null) return;

        _markRead(button.Payload);
        try
        {
            await _executeAction(button.Action, button.Payload);
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn("ViewModel", $"notification center action failed: {ex.Message}");
        }
    }

    /// <summary>退订历史变更（窗口关闭时调用，否则窗口实例无法回收）</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _unsubscribeChanged(_onHistoryChanged);
    }

    private void ClearAll()
    {
        _clearAll();
        Refresh();
    }

    /// <summary>清空历史 + 服务端同清（避免下次同步把已清条目拉回来）</summary>
    private static void DefaultClearAll()
    {
        Composition.AppContainer.Resolve<NotificationService>().ClearHistory();
        Composition.AppContainer.Resolve<NotificationSyncService>().ClearServer();
    }

    /// <summary>默认的线程切换：窗口在 UI 线程，历史变更可能来自 WS 线程</summary>
    private static void DefaultDispatch(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }
}
