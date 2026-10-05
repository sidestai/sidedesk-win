using System;
using System.Windows;

namespace SideDesk
{
    /// <summary>
    /// 全局语音输入热键编排：启动键开始语音识别（底部语音按钮状态同步变化），
    /// 识别内容实时显示在 AI推荐 浮动窗；停止键结束识别并把累计文字粘贴到当前焦点位置。
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>最近一次由停止热键结束录音的时刻（静态，跨窗口共享）：同键切换时压制紧随的启动事件，避免停止后立即重新开始</summary>
        private static DateTime _lastVoiceStopAt = DateTime.MinValue;

        /// <summary>初始化语音热键订阅（窗口加载时调用，幂等由 _fcInited 同级时机保证只调一次）</summary>
        private void InitVoiceHotkey()
        {
            Composition.AppContainer.Resolve<Services.GlobalHotkeyService>().VoiceStartRequested += VoiceHotkey_OnStart;
            Composition.AppContainer.Resolve<Services.GlobalHotkeyService>().VoiceStopRequested += VoiceHotkey_OnStop;

            // 常驻订阅语音面板事件：识别文本实时刷新浮动窗（热键/按钮长按均适用）；按钮松开后显示并复制
            var panel = VoiceHotkeyPanel;
            if (panel != null)
            {
                panel.VoiceTextChanged += VoiceHotkey_OnTextChanged;
                panel.VoiceButtonSessionCompleted += VoiceButton_OnCompleted;
                panel.VoiceTranscriptChanged += VoiceInject_OnTranscript;   // 模式 a 注入（ADR-0014）
            }

            Closed += (_, _) =>
            {
                Composition.AppContainer.Resolve<Services.GlobalHotkeyService>().VoiceStartRequested -= VoiceHotkey_OnStart;
                Composition.AppContainer.Resolve<Services.GlobalHotkeyService>().VoiceStopRequested -= VoiceHotkey_OnStop;
                var p = VoiceHotkeyPanel;
                if (p != null)
                {
                    p.VoiceTextChanged -= VoiceHotkey_OnTextChanged;
                    p.VoiceButtonSessionCompleted -= VoiceButton_OnCompleted;
                    p.VoiceTranscriptChanged -= VoiceInject_OnTranscript;
                }
            };
        }

        /// <summary>本窗口语音面板（本地模式面板内的语音输入工具）</summary>
        private Controls.NativeModePanel? VoiceHotkeyPanel => sidebarPanel?.nativePanel;

        /// <summary>启动热键：开始语音识别；识别内容实时刷新到 AI推荐 浮动窗</summary>
        private void VoiceHotkey_OnStart()
        {
            try
            {
                // 同键切换：本次按键已由停止事件结束录音，跳过紧随的启动事件实现「再按一次停止」
                if ((DateTime.UtcNow - _lastVoiceStopAt).TotalMilliseconds < 500)
                {
                    Framework.RuntimeLog.Info("[VoiceHotkey] start 被压制（500ms 停后窗口）"); // #82 取证
                    return;
                }

                var panel = VoiceHotkeyPanel;
                if (panel == null) { Framework.RuntimeLog.Info("[VoiceHotkey] start 早退：无语音面板"); return; }
                // 已有主窗口在录音则不重复启动
                if (panel.IsVoiceRecording) { Framework.RuntimeLog.Info("[VoiceHotkey] start 早退：已在录音"); return; }
                foreach (Window w in Application.Current.Windows)
                {
                    if (w is MainWindow other && other != this && other.VoiceHotkeyPanel?.IsVoiceRecording == true)
                    {
                        Framework.RuntimeLog.Info("[VoiceHotkey] start 早退：其他窗口录音中"); // #82 取证
                        return;
                    }
                }

                // 模式 a（ADR-0014）：抓目标窗口必须早于任何 SideDesk 窗口显示——
                // StartVoiceFromHotkey 会延后弹浮动窗/气泡，那之后前台窗口就不是用户的应用了
                BeginVoiceInjectionIfNeeded();
                if (!panel.StartVoiceFromHotkey())
                {
                    CancelVoiceInjection();
                    return;
                }

                // 识别内容展示在 AI推荐 浮动窗（浮动窗总开关关闭时跳过展示，不影响识别与粘贴）
                if (Framework.AppSettings.Instance.FloatingContextEnabled)
                    ShowFloatingContext(FloatingContextSource.Voice, Framework.Lang.T("settings.aiPicks"),
                        Framework.Lang.T("nativePanel.listening"), "voice");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceHotkey] start error: {ex.Message}");
            }
        }

        /// <summary>识别文本实时更新：刷新浮动窗内容</summary>
        private void VoiceHotkey_OnTextChanged(string text)
        {
            try
            {
                if (!Framework.AppSettings.Instance.FloatingContextEnabled) return;
                string content = string.IsNullOrWhiteSpace(text) ? Framework.Lang.T("nativePanel.listening") : text;
                ShowFloatingContext(FloatingContextSource.Voice, Framework.Lang.T("settings.aiPicks"), content, "voice");
            }
            catch { }
        }

        /// <summary>停止热键：结束识别（等待引擎尾段冲刷），把累计文字粘贴到当前焦点位置</summary>
        private async void VoiceHotkey_OnStop()
        {
            try
            {
                var panel = VoiceHotkeyPanel;
                if (panel == null) { Framework.RuntimeLog.Info("[VoiceHotkey] stop 早退：无语音面板"); return; }
                // 未在录音：停止事件无事可做（同键切换时由后续启动事件开始录音）
                if (!panel.IsVoiceRecording) { Framework.RuntimeLog.Info("[VoiceHotkey] stop 早退：未在录音（状态与UI可能脱节，#82 取证）"); return; }

                // 停止已受理即打点：同键切换时压制各窗口紧随的启动事件，实现「再按一次停止」
                // （须在 await 前打点——冲刷期间到来的启动事件也属"本次按键"）
                _lastVoiceStopAt = DateTime.UtcNow;
                string text = await panel.StopVoiceFromHotkeyAsync();
                // ASR 观测（#82）：识别文本必须留痕——此前空文本静默 return，语音链路断在应用侧无从取证
                Framework.RuntimeLog.Info($"[VoiceHotkey] ASR 结果: " + (string.IsNullOrWhiteSpace(text) ? "(空)" : $"[{text.Length}字] {text}"));

                // 模式 a 收尾（ADR-0014）：把「还需粘贴什么」算出来。null = 无需粘贴。
                // 必须在空文本早退之前调用——否则注入会话不会被清理，遗留目标窗口句柄。
                string? toPaste = EndVoiceInjection(text);

                if (string.IsNullOrWhiteSpace(text)) return;

                // 浮动窗保留最终文本，方便继续查看或点「问AI」
                if (Framework.AppSettings.Instance.FloatingContextEnabled)
                    ShowFloatingContext(FloatingContextSource.Voice, Framework.Lang.T("settings.aiPicks"), text, "voice");

                // 模式 a 已把文本边说边打进目标应用（或只剩空字符串）→ 不再粘贴，避免重复
                if (string.IsNullOrWhiteSpace(toPaste)) return;

                // Agent 网关桥（#65/#80）：auto 模式下全量文本先经边车三分类
                // （PASTE/CHAT/AGENT），paste/失败回退粘贴；prefix 模式维持前缀门。
                RouteOrPaste(toPaste, PasteTextToForeground);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceHotkey] stop error: {ex.Message}");
            }
        }

        /// <summary>
        /// 按钮按住说话结束（松开）：累计文本显示到 AI推荐 浮动窗，并复制到剪贴板。
        /// 任务前缀文本同热键路径一样路由下发（#65/#69）——按钮是语音主入口，接线不可缺。
        /// </summary>
        private void VoiceButton_OnCompleted(string text)
        {
            try
            {
                // ASR 观测（#82）：按钮路径同样留痕（空文本不再静默）
                Framework.RuntimeLog.Info($"[VoiceButton] ASR 结果: " + (string.IsNullOrWhiteSpace(text) ? "(空)" : $"[{text.Length}字] {text}"));
                if (string.IsNullOrWhiteSpace(text)) return;

                if (Framework.AppSettings.Instance.FloatingContextEnabled)
                    ShowFloatingContext(FloatingContextSource.Voice, Framework.Lang.T("settings.aiPicks"), text, "voice");

                RouteOrPaste(text, t => { try { Clipboard.SetText(t); } catch { } });
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceButton] finish error: {ex.Message}");
            }
        }

        /// <summary>
        /// 语音文本统一出口（#80）：routeMode=auto → 全量先 dispatch 三分类，
        /// 结果为 paste 或失败（null）时回退本地动作（粘贴/复制）；routeMode=prefix → 维持「任务」前缀门。
        /// 回退动作经 Dispatcher 回 UI 线程（剪贴板与 SendInput 均要求）。
        /// </summary>
        private static void RouteOrPaste(string text, Action<string> fallback)
        {
            var auto = Framework.Tuning.String("router", "routeMode", "auto") == "auto";
            if (!auto)
            {
                if (Services.AgentGateway.AgentGatewayClient.LooksLikeTask(text))
                {
                    _ = Services.AgentGateway.AgentGatewayClient.DispatchAsync(text);
                    return;
                }
                fallback(text);
                return;
            }
            _ = Task.Run(async () =>
            {
                var mode = await Services.AgentGateway.AgentGatewayClient.DispatchAsync(text);
                Framework.RuntimeLog.Info($"[VoiceHotkey] 路由结果: mode={mode ?? "null(失败)"}"); // #82 取证链
                if (mode != "chat" && mode != "agent")
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => fallback(text));
            });
        }

        /// <summary>把文本粘贴到当前前台窗口的焦点位置（记录前台窗口 → 剪贴板 → 模拟 Ctrl+V → 恢复原剪贴板文本）</summary>
        private static void PasteTextToForeground(string text)
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            string? prevClip = null;
            try { if (Clipboard.ContainsText()) prevClip = Clipboard.GetText(); } catch { }

            Clipboard.SetText(text);
            try
            {
                // 确保粘贴目标是触发前的前台窗口（期间 SideDesk 自身窗口不应抢占焦点）
                if (fg != IntPtr.Zero) NativeMethods.SetForegroundWindow(fg);
                SendCtrlV();
            }
            finally
            {
                // 延迟恢复剪贴板，给前台应用完成粘贴留出时间
                _ = System.Threading.Tasks.Task.Delay(800).ContinueWith(_ =>
                {
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (prevClip != null) Clipboard.SetText(prevClip);
                        }
                        catch { }
                    }));
                });
            }
        }

        /// <summary>模拟按下并释放 Ctrl+V</summary>
        private static void SendCtrlV()
        {
            NativeMethods.keybd_event(NativeMethods.VK_CONTROL_KEY, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_V_KEY, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_V_KEY, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            NativeMethods.keybd_event(NativeMethods.VK_CONTROL_KEY, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }
}
