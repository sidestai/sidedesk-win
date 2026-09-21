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
            Services.GlobalHotkeyService.Instance.VoiceStartRequested += VoiceHotkey_OnStart;
            Services.GlobalHotkeyService.Instance.VoiceStopRequested += VoiceHotkey_OnStop;

            // 常驻订阅语音面板事件：识别文本实时刷新浮动窗（热键/按钮长按均适用）；按钮松开后显示并复制
            var panel = VoiceHotkeyPanel;
            if (panel != null)
            {
                panel.VoiceTextChanged += VoiceHotkey_OnTextChanged;
                panel.VoiceButtonSessionCompleted += VoiceButton_OnCompleted;
            }

            Closed += (_, _) =>
            {
                Services.GlobalHotkeyService.Instance.VoiceStartRequested -= VoiceHotkey_OnStart;
                Services.GlobalHotkeyService.Instance.VoiceStopRequested -= VoiceHotkey_OnStop;
                var p = VoiceHotkeyPanel;
                if (p != null)
                {
                    p.VoiceTextChanged -= VoiceHotkey_OnTextChanged;
                    p.VoiceButtonSessionCompleted -= VoiceButton_OnCompleted;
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
                if ((DateTime.UtcNow - _lastVoiceStopAt).TotalMilliseconds < 500) return;

                var panel = VoiceHotkeyPanel;
                if (panel == null) return;
                // 已有主窗口在录音则不重复启动
                if (panel.IsVoiceRecording) return;
                foreach (Window w in Application.Current.Windows)
                {
                    if (w is MainWindow other && other != this && other.VoiceHotkeyPanel?.IsVoiceRecording == true)
                        return;
                }

                if (!panel.StartVoiceFromHotkey()) return;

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

        /// <summary>停止热键：结束识别，把累计文字粘贴到当前焦点位置</summary>
        private void VoiceHotkey_OnStop()
        {
            try
            {
                var panel = VoiceHotkeyPanel;
                if (panel == null) return;
                // 未在录音：停止事件无事可做（同键切换时由后续启动事件开始录音）
                if (!panel.IsVoiceRecording) return;

                string text = panel.StopVoiceFromHotkey();
                // 本次按键已完成停止：同键切换时压制各窗口紧随的启动事件，实现「再按一次停止」
                _lastVoiceStopAt = DateTime.UtcNow;
                if (string.IsNullOrWhiteSpace(text)) return;

                // 浮动窗保留最终文本，方便继续查看或点「问AI」
                if (Framework.AppSettings.Instance.FloatingContextEnabled)
                    ShowFloatingContext(FloatingContextSource.Voice, Framework.Lang.T("settings.aiPicks"), text, "voice");

                // Agent 网关桥（#65）：任务前缀文本路由下发（ACP/MCP/CLI 三通道，边车执行），
                // 不再粘贴；普通听写文本照常粘贴。失败/进度经通知人话汇报。
                if (Services.AgentGateway.AgentGatewayClient.LooksLikeTask(text))
                {
                    _ = Services.AgentGateway.AgentGatewayClient.DispatchAsync(text);
                    return;
                }

                PasteTextToForeground(text);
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
                if (string.IsNullOrWhiteSpace(text)) return;

                if (Framework.AppSettings.Instance.FloatingContextEnabled)
                    ShowFloatingContext(FloatingContextSource.Voice, Framework.Lang.T("settings.aiPicks"), text, "voice");

                // 任务路由（与 VoiceHotkey_OnStop 同语义）：前缀命中 → 边车分类并分发（chat/agent），
                // 不再复制原始任务文本到剪贴板（路由结果经通知回落）
                if (Services.AgentGateway.AgentGatewayClient.LooksLikeTask(text))
                {
                    _ = Services.AgentGateway.AgentGatewayClient.DispatchAsync(text);
                    return;
                }

                try { Clipboard.SetText(text); } catch { }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceButton] finish error: {ex.Message}");
            }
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
