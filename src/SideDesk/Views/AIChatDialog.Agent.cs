using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Services.AgentGateway;

namespace SideDesk;

/// <summary>
/// AIChatDialog 的 Agent 模式（#363）：可插拔引擎（claude 等 CLI agent，gateway /sessions 会话 API）
/// 的统一前端。复用对话框既有气泡/输入区，模式切换走 _modelCombo 的 "__agent__:{engineId}" 标记项
/// （与 "__web__" 网页版项同一多路复用模式）。
/// 会话生命周期：首次发送时懒建（引擎进程即拉起），换引擎/关对话框即释放；
/// 事件经 SSE 订阅回流，回合终态（done/failed/cancelled）复位输入区。
/// </summary>
public partial class AIChatDialog
{
    /// <summary>引擎项 Tag 前缀（与 WebModeTag 同风格的多路复用标记）。</summary>
    private const string AgentModeTagPrefix = "__agent__:";

    private string? _agentEngine;            // 非 null = 当前处于 Agent 模式
    private string? _agentSessionId;         // gateway 侧会话 id
    private CancellationTokenSource? _agentCts;
    private TextBlock? _agentStreamMsg;      // 当前流式气泡（tool_call 事件后另起新气泡）
    private string _agentStreamText = "";
    private Border? _agentPermissionBar;     // 待应答的权限确认条（#575）：回合终态/释放会话时撤下
    private List<AgentGatewayClient.SessionEngineInfo>? _agentEngineInfos;   // 引擎探测缓存：RefreshModelCombo 重建下拉时重挂 Agent 项

    /// <summary>引擎记忆落盘缝隙（集成测试注入 fake，避免碰生产 app-settings.json）。</summary>
    internal Services.IGeneralSeam AgentSeam { get; set; } = new Services.GeneralSeam();

    internal static bool IsAgentTag(string? tag) =>
        tag?.StartsWith(AgentModeTagPrefix, StringComparison.Ordinal) == true;

    internal static string AgentEngineFromTag(string tag) => tag[AgentModeTagPrefix.Length..];

    /// <summary>向服务商下拉追加已安装的 Agent 引擎项（异步探测，Show 后 fire-and-forget）。</summary>
    internal async Task RefreshAgentEnginesAsync()
    {
        var engines = await AgentGatewayClient.GetSessionEnginesAsync();
        if (engines == null || engines.Count == 0) return;
        _agentEngineInfos = engines;
        // 探测返回时对话框可能已关闭/切换过：控件引用判空（与本类各使用点同一纪律）
        if (_modelCombo is not { } combo) return;
        AppendAgentEngineItems(combo);
        RestoreAgentEngineSelection(combo);
    }

    /// <summary>把缓存的引擎项挂进下拉（幂等：同 Tag 不重复挂）。RefreshModelCombo 清空重建后也会回调这里。</summary>
    private void AppendAgentEngineItems(ComboBox combo)
    {
        if (_agentEngineInfos == null) return;
        foreach (var e in _agentEngineInfos)
        {
            var tag = AgentModeTagPrefix + e.Id;
            var exists = false;
            foreach (ComboBoxItem item in combo.Items)
                if (Equals(item.Tag, tag)) { exists = true; break; }
            if (exists) continue;
            combo.Items.Add(new ComboBoxItem
            {
                Content = e.DisplayName + Framework.Lang.T("aiChat.agentSuffix"),
                Tag = tag,
            });
        }
    }

    /// <summary>回选用户上次显式选择的 Agent 引擎（选中即触发 SelectionChanged → SwitchToAgentMode）。</summary>
    private void RestoreAgentEngineSelection(ComboBox combo)
    {
        var saved = AgentSeam.AgentEngine;
        if (saved.Length == 0) return;
        var tag = AgentModeTagPrefix + saved;
        foreach (ComboBoxItem item in combo.Items)
        {
            if (Equals(item.Tag, tag)) { combo.SelectedItem = item; return; }
        }
    }

    /// <summary>用户显式切离 Agent 模式时清除引擎记忆（回选语义只认最后一次显式选择；程序性切换不调这里）。</summary>
    private void ClearAgentEngineMemory()
    {
        var seam = AgentSeam;
        if (seam.AgentEngine.Length > 0)
        {
            seam.AgentEngine = "";
            seam.Save();
        }
    }

    /// <summary>切换到 Agent 模式：复用本地对话的气泡区与输入区，记住引擎选择。</summary>
    private void SwitchToAgentMode(string engineId)
    {
        if (_webView is not { } webView) return;   // 对话框已关闭
        if (_agentEngine != engineId) CleanupAgentSession();   // 换引擎 = 旧会话作废
        _agentEngine = engineId;
        webView.Visibility = Visibility.Collapsed;
        if (_chatScrollViewer != null) _chatScrollViewer.Visibility = Visibility.Visible;
        if (_inputPanel != null) _inputPanel.Visibility = Visibility.Visible;
        if (_statusText != null) _statusText.Text = Framework.Lang.T("common.ready");

        // 经 GeneralSeam 落盘（与设置页同一缝隙，不直取 App shell）
        var seam = AgentSeam;
        if (seam.AgentEngine != engineId)
        {
            seam.AgentEngine = engineId;
            seam.Save();
        }
    }

    /// <summary>Agent 模式发送：懒建会话 → 订阅事件流 → 下发本轮输入。回合终态由事件处理器复位 UI。</summary>
    internal async Task<bool> AgentSendCoreAsync(string text)
    {
        if (_inputBox is not { } inputBox || _sendBtn is not { } sendBtn || _statusText is not { } statusText) return false;
        if (_agentEngine is not { } engine) return false;

        AddMessage("user", text);
        inputBox.Text = "";
        inputBox.IsEnabled = false;
        // 回合进行中发送钮变「取消」（批 1 取消 = 终结会话，见 CancelAgentTurn）
        sendBtn.Content = Framework.Lang.T("common.cancel");
        sendBtn.IsEnabled = true;
        _isProcessing = true;
        _agentStreamMsg = null;
        _agentStreamText = "";

        if (_agentSessionId == null)
        {
            statusText.Text = Framework.Lang.TF("aiChat.agentConnecting", engine);
            var created = await AgentGatewayClient.CreateSessionAsync(engine);
            if (!created.Ok || created.SessionId == null)
            {
                AddMessage("system", created.Error == "engine_not_installed" || created.Error == "no_session_support"
                    ? Framework.Lang.TF("aiChat.agentEngineUnavailable", engine)
                    : Framework.Lang.TF("aiChat.agentUnavailable", created.Error ?? "-"));
                ResetAgentTurnUi();
                return false;
            }
            _agentSessionId = created.SessionId;
            _agentCts = new CancellationTokenSource();
            var sid = created.SessionId;
            var cts = _agentCts;
            // SSE 订阅先行（事件可能先于 prompt 响应到达）；订阅任务随会话存活，不进 await 链
            _ = Task.Run(async () =>
            {
                var ok = await AgentGatewayClient.SubscribeSessionEventsAsync(sid, HandleAgentEvent, cts.Token);
                if (!ok) RunOnUi(() => AddMessage("system", Framework.Lang.T("aiChat.agentDisconnected")));
            });
        }

        statusText.Text = Framework.Lang.T("aiChat.thinking");
        if (!await AgentGatewayClient.PromptSessionAsync(_agentSessionId, text))
        {
            AddMessage("system", Framework.Lang.TF("aiChat.agentUnavailable", "prompt rejected"));
            ResetAgentTurnUi();
            return false;
        }
        return true;
    }

    /// <summary>会话事件 → UI（SSE 线程回调，统一 Dispatcher 收口）。</summary>
    private void HandleAgentEvent(AgentGatewayClient.SessionEvent ev) => RunOnUi(() => ApplyAgentEvent(ev));

    private void RunOnUi(Action action)
    {
        try
        {
            var d = _dialog?.Dispatcher;
            if (d == null || d.CheckAccess()) action();
            else d.Invoke(action);
        }
        catch { } // 静默: 对话框已关闭——事件到达晚于释放是正常竞态，无可处理的故障
    }

    private void ApplyAgentEvent(AgentGatewayClient.SessionEvent ev)
    {
        switch (ev.Kind)
        {
            case "session_init":
                if (_statusText != null) _statusText.Text = Framework.Lang.T("common.ready");
                break;
            case "text_delta":
                AppendAgentText(ev.Arg ?? "");
                break;
            case "thinking":
                // 思考流只进状态栏（截断防刷屏），不进气泡
                if (_statusText != null && ev.Arg != null)
                    _statusText.Text = TruncateForDisplay(ev.Arg.Replace('\n', ' '), 40);
                break;
            case "tool_call":
                // 工具调用折叠行（居中系统样式）；其后的文本另起新气泡
                _agentStreamMsg = null;
                _agentStreamText = "";
                AddMessage("system", Framework.Lang.TF("aiChat.agentToolCall", ev.Arg ?? "tool"));
                break;
            case "permission_request":
                // 引擎在等应答，不显示就等于永久卡住（#575）
                ShowAgentPermissionBar(ev);
                break;
            case "done":
                // 引擎只给最终结果而未流式时兜底成一条完整气泡
                if (_agentStreamMsg == null && !string.IsNullOrEmpty(ev.Arg))
                    AddMessage("assistant", ev.Arg);
                // 回合统计进状态栏（秒数缺省=引擎未报，回退就绪态）
                if (_statusText != null)
                    _statusText.Text = ev.Seconds is { } sec
                        ? Framework.Lang.TF("aiChat.agentTurnDone", sec.ToString("0.0"), ev.Turns)
                        : Framework.Lang.T("common.ready");
                ResetAgentTurnUi();
                break;
            case "failed":
                AddMessage("system", Framework.Lang.TF("aiChat.agentFailed", ev.Arg ?? "-"));
                ResetAgentTurnUi();
                break;
            case "cancelled":
                ResetAgentTurnUi();
                break;
        }
    }

    /// <summary>
    /// 渲染权限确认条（#575）。边车已按 #361 批 3 的约定把 ACP 的 session/request_permission
    /// 改成上抛（不再自动应答），宿主不接这一路的结果是：引擎一直等应答、回合永不结束，
    /// 而界面上没有任何提示。选项清单与 requestId 都随事件到达，UI 只负责转达用户的选择。
    /// </summary>
    private void ShowAgentPermissionBar(AgentGatewayClient.SessionEvent ev)
    {
        if (_chatStack is not { } chatStack) return;
        if (_agentSessionId is not { } sessionId || ev.RequestId is not { } requestId) return;
        HideAgentPermissionBar();   // 上一条未答又来新的：撤掉旧的（未答请求由边车在会话终结时收口）

        var title = new TextBlock
        {
            Text = Framework.Lang.TF("aiChat.agentPermissionTitle", ev.Arg ?? "tool"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");

        var choiceRow = new WrapPanel();
        foreach (var opt in ev.Options ?? new List<AgentGatewayClient.PermissionOptionInfo>())
        {
            if (string.IsNullOrEmpty(opt.OptionId)) continue;
            var optionId = opt.OptionId!;
            var choose = new Button { Content = string.IsNullOrEmpty(opt.Name) ? optionId : opt.Name, MinHeight = 28, MinWidth = 72, Margin = new Thickness(0, 0, 6, 0) }
                .Res(FrameworkElement.StyleProperty, "StandardButtonStyle");
            choose.Click += (_, _) => AnswerPermission(sessionId, requestId, optionId);
            choiceRow.Children.Add(choose);
        }
        var reject = new Button { Content = Framework.Lang.T("aiChat.agentPermissionReject"), MinHeight = 28, MinWidth = 72 }
            .Res(FrameworkElement.StyleProperty, "GhostButtonStyle");
        reject.Click += (_, _) => AnswerPermission(sessionId, requestId, null);
        choiceRow.Children.Add(reject);

        var bar = new Border
        {
            CornerRadius = Services.ThemeTokens.Radius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 380,
            Child = new StackPanel { Children = { title, choiceRow } },
        };
        bar.SetResourceReference(Border.BackgroundProperty, "BrushInputBG");
        _agentPermissionBar = bar;
        chatStack.Children.Add(bar);
        _chatScrollViewer?.ScrollToBottom();
        if (_statusText != null) _statusText.Text = title.Text;
    }

    /// <summary>应答权限请求：撤下确认条（一次请求只答一次）+ 回传选择；optionId=null = 拒绝。</summary>
    private void AnswerPermission(string sessionId, string requestId, string? optionId)
    {
        HideAgentPermissionBar();
        _ = AgentGatewayClient.RespondPermissionAsync(sessionId, requestId, optionId);
        if (_statusText != null) _statusText.Text = Framework.Lang.T("aiChat.thinking");
    }

    /// <summary>撤下确认条（回合终态 / 释放会话 / 新请求顶替旧请求时）——避免留下按不动的悬挂 UI。</summary>
    private void HideAgentPermissionBar()
    {
        if (_agentPermissionBar is not { } bar) return;
        _agentPermissionBar = null;
        _chatStack?.Children.Remove(bar);
    }

    /// <summary>流式追加到当前气泡（无气泡则新建；前缀 "AI: " 由 AddMessage 带）。</summary>
    private void AppendAgentText(string delta)
    {
        if (delta.Length == 0) return;
        _agentStreamMsg ??= AddMessage("assistant", "");
        if (_agentStreamMsg == null) return;   // 对话框已关闭
        _agentStreamText += delta;
        UpdateMessage(_agentStreamMsg, _agentStreamText);
    }

    /// <summary>回合终态复位输入区（与 SendMessageCore 的 finally 同一形状；发送钮文本复原）。</summary>
    private void ResetAgentTurnUi()
    {
        HideAgentPermissionBar();   // 回合已终态，悬着的确认条不再有意义
        _agentStreamMsg = null;
        _agentStreamText = "";
        if (_inputBox != null) { _inputBox.IsEnabled = true; _inputBox.Focus(); }
        if (_sendBtn != null)
        {
            _sendBtn.Content = Framework.Lang.T("common.send");
            _sendBtn.IsEnabled = true;
        }
        _isProcessing = false;
    }

    /// <summary>
    /// 取消进行中的回合（发送钮在回合中即取消钮）。
    /// 批 1 语义 = 终结整个会话：claude stream-json 无协议级中断，只能杀进程；
    /// 上下文随会话丢失（--resume 恢复在批 3，锚点 session_init 已落）。
    /// 取消后仍停留 Agent 模式，下一条消息懒建新会话。
    /// </summary>
    internal void CancelAgentTurn()
    {
        if (_agentEngine == null || !_isProcessing) return;
        CleanupAgentSession();   // cts 先断订阅、再通知边车 dispose——cancelled 帧无人接收，UI 在本地复位
        AddMessage("system", Framework.Lang.T("aiChat.agentCancelled"));
        if (_statusText != null) _statusText.Text = Framework.Lang.T("common.ready");
        ResetAgentTurnUi();
    }

    /// <summary>释放会话（换引擎/关对话框）：取消订阅 + 通知边车终结引擎进程。</summary>
    private void CleanupAgentSession()
    {
        HideAgentPermissionBar();
        var sid = Interlocked.Exchange(ref _agentSessionId, null);
        var cts = Interlocked.Exchange(ref _agentCts, null);
        if (cts != null) { try { cts.Cancel(); } catch { } cts.Dispose(); } // 静默: 已取消/已释放的 cts 再 Cancel 是幂等竞态
        if (sid != null) _ = AgentGatewayClient.DisposeSessionAsync(sid);
        _agentStreamMsg = null;
        _agentStreamText = "";
    }

    // ---------- E2E 集成测试观测面（#363）：只读取值 + 宿主注入，不参与产品行为 ----------

    /// <summary>离屏宿主注入：E2E 不创建可见窗口，注入未显示的 Window 仅为让 SSE 回调的
    /// RunOnUi 能经 Dispatcher 收口到构建线程（DispatcherObject 线程亲和）。</summary>
    internal void AttachHostForTest(System.Windows.Window host) => _dialog = host;

    internal System.Windows.Controls.ComboBox? ModelComboForTest => _modelCombo;

    internal bool IsProcessingForTest => _isProcessing;

    internal string? SendButtonTextForTest => _sendBtn?.Content as string;

    internal bool SendBtnEnabledForTest => _sendBtn?.IsEnabled ?? false;

    internal bool InputEnabledForTest => _inputBox?.IsEnabled ?? false;

    internal string? StatusTextForTest => _statusText?.Text;

    /// <summary>待应答的权限确认条（E2E 观察面，见 #575）；null = 当前无待答请求。</summary>
    internal Border? AgentPermissionBarForTest => _agentPermissionBar;

    /// <summary>全部气泡文本（逻辑树递归收集 Inlines 的 Run 文本，供断言）。</summary>
    internal IReadOnlyList<string> ChatTextsForTest
    {
        get
        {
            var texts = new List<string>();
            if (_chatStack != null) CollectTexts(_chatStack, texts);
            return texts;
        }
    }

    private static void CollectTexts(System.Windows.DependencyObject node, List<string> sink)
    {
        // 气泡文本控件是 Emoji.Wpf.TextBlock：Text 属性被遮蔽（视觉树遍历读回恒空串），
        // 逻辑树 + Inlines 的 Run 聚合对它与普通 TextBlock 都成立
        if (node is TextBlock tb)
        {
            var runs = string.Concat(tb.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
            if (runs.Length > 0) sink.Add(runs);
        }
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(node).OfType<System.Windows.DependencyObject>())
            CollectTexts(child, sink);
    }
}
