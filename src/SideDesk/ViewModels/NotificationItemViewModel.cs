using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>
/// 通知中心里的一条历史通知（[UI-2] #72 Stage 4b）。
/// <para>
/// 只承载**语义**（是否未读 / 是否展开 / 是否可展开 / 有无正文），红点、字重、截断、缩进
/// 全部由 XAML 的 DataTemplate + DataTrigger 决定 —— 换样式不必改 ViewModel。
/// </para>
/// </summary>
public sealed class NotificationItemViewModel : ViewModelBase
{
    private bool _isExpanded;

    /// <summary>标题单行是否放不下（由视图测量后回报，见 <see cref="UpdateTitleOverflow"/>）</summary>
    private bool _titleOverflows;

    public NotificationItemViewModel(NotificationPayload payload)
    {
        Payload = payload;
        // 与改造前一致的本地时间短格式
        TimeText = payload.Timestamp.ToString("MM-dd HH:mm");
        Buttons = (payload.Buttons ?? new List<NotificationAction>())
            .Select(a => new NotificationActionButtonViewModel(a, payload))
            .ToList();
    }

    /// <summary>原始载荷：命令执行与已读回传都需要它作上下文</summary>
    public NotificationPayload Payload { get; }

    /// <summary>通知 ID（刷新重建时据此恢复展开状态，与改造前 _expandedIds 同键）</summary>
    public string Id => Payload.Id;

    /// <summary>标题</summary>
    public string Title => Payload.Title ?? "";

    /// <summary>正文；为空时视图不渲染正文行</summary>
    public string? Body => string.IsNullOrEmpty(Payload.Body) ? null : Payload.Body;

    /// <summary>时间短文本（MM-dd HH:mm）</summary>
    public string TimeText { get; }

    /// <summary>未读且未陈旧（一个月内）：视图据此显示红点并加粗标题</summary>
    public bool IsUnread => Payload.ShowUnread;

    /// <summary>是否有正文</summary>
    public bool HasBody => !string.IsNullOrEmpty(Payload.Body);

    /// <summary>动作按钮（展开后才显示）；无按钮时为空集合</summary>
    public IReadOnlyList<NotificationActionButtonViewModel> Buttons { get; }

    /// <summary>是否有动作按钮（决定按钮行占位）</summary>
    public bool HasButtons => Buttons.Count > 0;

    /// <summary>展开态：点击条目切换（有正文/按钮，或标题放不下时才可切换）</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>是否可展开：有正文/按钮，或标题单行放不下 —— 后者只有视图量得出来</summary>
    public bool IsExpandable => HasBody || Buttons.Count > 0 || _titleOverflows;

    /// <summary>
    /// 视图测量回报「标题单行是否放不下」。
    /// 测量属表现层（需要 FormattedText + DPI），但结论是语义标志，故仍归 ViewModel 持有：
    /// 这样点击处理与箭头显隐共用同一判据，且不依赖布局时机。
    /// </summary>
    public void UpdateTitleOverflow(bool overflows)
    {
        if (_titleOverflows == overflows) return;
        _titleOverflows = overflows;
        OnPropertyChanged(nameof(IsExpandable));
    }
}

/// <summary>条目内的一个动作按钮：文案 + 要执行的动作 + 回传上下文。</summary>
public sealed class NotificationActionButtonViewModel
{
    public NotificationActionButtonViewModel(NotificationAction action, NotificationPayload payload)
    {
        Action = action;
        Payload = payload;
    }

    /// <summary>要执行的动作</summary>
    public NotificationAction Action { get; }

    /// <summary>动作所属通知（已读回传与 snooze 等动作的上下文）</summary>
    public NotificationPayload Payload { get; }

    /// <summary>按钮文案：动作自带 label 优先，缺省回落动作类型名（与改造前一致）</summary>
    public string Label => string.IsNullOrEmpty(Action.Label) ? Action.Type : Action.Label!;
}
