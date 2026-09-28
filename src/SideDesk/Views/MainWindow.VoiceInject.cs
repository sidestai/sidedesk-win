using System;
using System.Windows;
using SideDesk.Services.Voice;

namespace SideDesk
{
    /// <summary>
    /// 语音注入（模式 a）的 View 侧接线（ADR-0014）：抓目标窗口、跟随流式快照注入、收尾时只补粘剩余。
    ///
    /// <para>与模式 b（只在浮动窗显示、松手粘贴）的分岔点只有两处：会话开始是否建注入会话、
    /// 会话结束是否把整段交给粘贴。其余（识别、快照、路由）两条路共用。</para>
    ///
    /// <para><b>时序约束</b>：抓目标窗口必须发生在**任何 SideDesk 窗口显示之前**——
    /// 否则前台窗口会是我们自己，变成自己给自己打字。见 <see cref="BeginVoiceInjectionIfNeeded"/> 的调用点。</para>
    /// </summary>
    public partial class MainWindow
    {
        private VoiceInjectionSession? _voiceInjection;

        /// <summary>引擎快照到达（UI 线程）：模式 a 下立即按编辑计划落字。</summary>
        private void VoiceInject_OnTranscript(VoiceTranscript t)
        {
            try
            {
                _voiceInjection?.Apply(t);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("Voice", $"注入失败: {ex.Message}");
                _voiceInjection = null;   // 注入链路异常即放弃模式 a，收尾时整段粘贴兜底
            }
        }

        /// <summary>
        /// 会话开始：按设置决定是否开启注入。**必须在本轮任何 SideDesk 窗口显示之前调用**
        /// （<c>StartVoiceFromHotkey</c> 会延后弹浮动窗/气泡，那之后前台窗口就不是用户的应用了）。
        /// </summary>
        private void BeginVoiceInjectionIfNeeded()
        {
            _voiceInjection = null;
            var settings = (Application.Current as App)?.AppSettings;
            if (!string.Equals(settings?.VoiceOutputMode, "inject", StringComparison.OrdinalIgnoreCase)) return;

            _voiceInjection = new VoiceInjectionSession(
                VoiceTargetWindow.Capture(),
                settings?.VoiceInjectMaxRetract ?? 12,
                Services.AgentGateway.AgentGatewayClient.LooksLikeTask);

            Framework.RuntimeLog.Info("Voice", "模式 a（边说边注入）已开启");
        }

        /// <summary>启动失败时丢弃注入会话（避免下一轮误用残留的目标窗口句柄）。</summary>
        private void CancelVoiceInjection() => _voiceInjection = null;

        /// <summary>
        /// 会话结束：收尾注入。返回**仍需粘贴的文本**；null 表示无需粘贴。
        /// <list type="bullet">
        /// <item>模式 b（无注入会话）→ 返回全量文本，走既有粘贴/路由路径</item>
        /// <item>模式 a 收尾成功 → 返回 null（文本已在目标应用里）</item>
        /// <item>模式 a 已降级 → 返回**尚未打进去的剩余部分**，只补粘剩余，避免重复</item>
        /// </list>
        /// </summary>
        private string? EndVoiceInjection(string finalText)
        {
            var session = _voiceInjection;
            _voiceInjection = null;
            if (session == null) return finalText;

            finalText ??= "";
            if (session.Complete(finalText)) return null;

            var injected = session.InjectedText;
            if (injected.Length > 0 && finalText.StartsWith(injected, StringComparison.Ordinal))
                return finalText.Substring(injected.Length);
            return finalText;
        }
    }
}
