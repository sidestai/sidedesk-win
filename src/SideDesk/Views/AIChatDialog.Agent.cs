using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    internal static bool IsAgentTag(string? tag) =>
        tag?.StartsWith(AgentModeTagPrefix, StringComparison.Ordinal) == true;

    internal static string AgentEngineFromTag(string tag) => tag[AgentModeTagPrefix.Length..];

    /// <summary>向服务商下拉追加已安装的 Agent 引擎项（异步探测，Show 后 fire-and-forget）。</summary>
    private async Task RefreshAgentEnginesAsync()
    {
        var engines = await AgentGatewayClient.GetSessionEnginesAsync();
        if (engines == null || engines.Count == 0) return;
        // 探测返回时对话框可能已关闭/切换过：控件引用判空（与本类各使用点同一纪律）
        if (_modelCombo is not { } combo) return;
        foreach (var e in engines)
        {
            combo.Items.Add(new ComboBoxItem
            {
                Content = e.DisplayName + Framework.Lang.T("aiChat.agentSuffix"),
                Tag = AgentModeTagPrefix + e.Id,
            });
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
        var seam = new Services.GeneralSeam();
        if (seam.AgentEngine != engineId)
        {
            seam.AgentEngine = engineId;
            seam.Save();
        }
    }

    /// <summary>Agent 模式发送：懒建会话 → 订阅事件流 → 下发本轮输入。回合终态由事件处理器复位 UI。</summary>
    private async Task<bool> AgentSendCoreAsync(string text)
    {
        if (_inputBox is not { } inputBox || _sendBtn is not { } sendBtn || _statusText is not { } statusText) return false;
        if (_agentEngine is not { } engine) return false;

        AddMessage("user", text);
        inputBox.Text = "";
        inputBox.IsEnabled = false;
        sendBtn.IsEnabled = false;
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
        catch { } // 静默: 对话框已关闭，事件到达晚于释放是正常竞态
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
                // 权限确认条（批 3）：展示工具名 + 选项按钮，用户点击后应答
                _agentStreamMsg = null;
                _agentStreamText = "";
                ShowPermissionRequest(ev);
                break;
            case "done":
                // 引擎只给最终结果而未流式时兜底成一条完整气泡
                if (_agentStreamMsg == null && !string.IsNullOrEmpty(ev.Arg))
                    AddMessage("assistant", ev.Arg);
                if (_statusText != null) _statusText.Text = Framework.Lang.T("common.ready");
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

    /// <summary>流式追加到当前气泡（无气泡则新建；前缀 "AI: " 由 AddMessage 带）。</summary>
    private void AppendAgentText(string delta)
    {
        if (delta.Length == 0) return;
        _agentStreamMsg ??= AddMessage("assistant", "");
        if (_agentStreamMsg == null) return;   // 对话框已关闭
        _agentStreamText += delta;
        UpdateMessage(_agentStreamMsg, _agentStreamText);
    }

    /// <summary>权限确认条（批 3）：工具名 + 选项按钮（含拒绝），点击后应答并移除该条。</summary>
    private void ShowPermissionRequest(AgentGatewayClient.SessionEvent ev)
    {
        if (_chatStack is not { } chatStack || _agentSessionId is not { } sid) return;
        var toolName = ev.Arg ?? "tool";
        var requestId = ev.RequestId ?? "";
        if (requestId.Length == 0) return;

        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = Framework.Lang.TF("aiChat.agentPermissionTitle", toolName),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
        });
        var btnRow = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };

        // 引擎选项（optionId 非空的才可点击）
        var options = ev.Options ?? new System.Collections.Generic.List<AgentGatewayClient.PermissionOptionInfo>();
        foreach (var opt in options)
        {
            if (opt.OptionId is not { Length: > 0 } optionId) continue;
            var label = string.IsNullOrEmpty(opt.Name) ? optionId : opt.Name!;
            var btn = new Button { Content = label, Margin = new Thickness(4, 0, 0, 0), MinWidth = 80 };
            btn.Click += async (_, _) =>
            {
                btnRow.IsEnabled = false;
                await AgentGatewayClient.RespondPermissionAsync(sid, requestId, optionId);
                chatStack.Children.Remove(panel);
            };
            btnRow.Children.Add(btn);
        }
        // 拒绝按钮（optionId = null → 引擎侧 cancelled）
        var rejectBtn = new Button
        {
            Content = Framework.Lang.T("aiChat.agentPermissionReject"),
            Margin = new Thickness(4, 0, 0, 0),
            MinWidth = 80,
        };
        rejectBtn.Click += async (_, _) =>
        {
            btnRow.IsEnabled = false;
            await AgentGatewayClient.RespondPermissionAsync(sid, requestId, null);
            chatStack.Children.Remove(panel);
        };
        btnRow.Children.Add(rejectBtn);
        panel.Children.Add(btnRow);
        chatStack.Children.Add(panel);
        _chatScrollViewer?.ScrollToBottom();
    }

    /// <summary>回合终态复位输入区（与 SendMessageCore 的 finally 同一形状）。</summary>
    private void ResetAgentTurnUi()
    {
        _agentStreamMsg = null;
        _agentStreamText = "";
        if (_inputBox != null) { _inputBox.IsEnabled = true; _inputBox.Focus(); }
        if (_sendBtn != null) _sendBtn.IsEnabled = true;
        _isProcessing = false;
    }

    /// <summary>释放会话（换引擎/关对话框）：取消订阅 + 通知边车终结引擎进程。</summary>
    private void CleanupAgentSession()
    {
        var sid = Interlocked.Exchange(ref _agentSessionId, null);
        var cts = Interlocked.Exchange(ref _agentCts, null);
        if (cts != null) { try { cts.Cancel(); } catch (Exception ex) { Framework.RuntimeLog.Debug("[AIChatDialog] 取消订阅令牌时抛错（会话可能已释放）: " + ex.Message); } cts.Dispose(); }
        if (sid != null) _ = AgentGatewayClient.DisposeSessionAsync(sid);
        _agentStreamMsg = null;
        _agentStreamText = "";
    }
}
