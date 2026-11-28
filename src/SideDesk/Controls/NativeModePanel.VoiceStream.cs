using SideDesk.Framework;
using System;
using System.Windows.Threading;
using SideDesk.Services.Voice;

namespace SideDesk.Controls
{
    /// <summary>
    /// 语音流式快照的 UI 接线（ADR-0014）：把引擎的高频快照**节流**成 120ms 一次的 UI 刷新。
    ///
    /// <para><b>为什么必须节流</b>：引擎的解码节拍是 400ms 一次、下行还有中间结果，
    /// 实测可达 2-8 次/秒；每次刷新会走 <c>ShowFloatingContext</c>（建窗/布局/夹位）。
    /// 把这个频率直接打到布局上是可感的卡顿源。120ms 节流把 UI 频率与解码频率解耦。</para>
    ///
    /// <para><b>只置脏位、不在事件里刷 UI</b>：引擎事件可能从任意线程来（已由
    /// <c>UiDispatch.Send</c> 切到 UI 线程），事件处理器只写缓冲 + 置脏位；
    /// 真正的刷新在定时器里做。这样即使引擎突然爆发式推送，UI 也只按自己的节奏走。</para>
    /// </summary>
    public partial class NativeModePanel
    {
        /// <summary>UI 刷新节拍（毫秒）：与解码节拍解耦</summary>
        private const int VoiceUiPumpMs = 120;

        private readonly VoiceSessionBuffer _sessionBuffer = new();
        private DispatcherTimer? _voiceUiPump;
        private bool _voiceUiDirty;

        /// <summary>
        /// 流式快照（ADR-0014）：出字位置模式 a（注入）与「整理文字」消费它；
        /// 非流式引擎档（SAPI/Whisper）只在会话结束时触发一次。与既有的
        /// <see cref="VoiceTextChanged"/> 并存——后者是字符串通道，保持既有订阅方零改动。
        /// </summary>
        public event Action<VoiceTranscript>? VoiceTranscriptChanged;

        /// <summary>引擎快照到达（UI 线程）：只写缓冲 + 置脏位，不刷 UI。</summary>
        private void ApplyTranscript(VoiceTranscript t)
        {
            if (!_voiceSession) return;
            if (_sessionBuffer.Apply(t)) _voiceUiDirty = true;
        }

        /// <summary>非流式引擎的整句到达（SAPI/Whisper）：整句即稳定，水位线推到末尾。</summary>
        private void AppendSentenceToSession(string sentence)
        {
            if (!_voiceSession) return;
            if (_sessionBuffer.AppendSentence(sentence)) _voiceUiDirty = true;
        }

        /// <summary>会话开始：启动 UI 泵（幂等）</summary>
        private void StartVoiceUiPump()
        {
            _voiceUiDirty = false;
            if (_voiceUiPump != null) return;
            _voiceUiPump = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(VoiceUiPumpMs),
            };
            _voiceUiPump.Tick += (_, _) => PumpVoiceUi();
            _voiceUiPump.Start();
        }

        /// <summary>会话结束：停泵并**立即冲一次**（保证最后一帧快照不丢）</summary>
        private void StopVoiceUiPump()
        {
            _voiceUiPump?.Stop();
            _voiceUiPump = null;
            PumpVoiceUi();   // 尾帧兜底：定时器可能刚好错过了最后一次置脏
        }

        private void PumpVoiceUi()
        {
            if (!_voiceUiDirty) return;
            _voiceUiDirty = false;

            var text = _sessionBuffer.Text;
            if (_voiceOrbRef != null)
            {
                try { _voiceOrbRef.ShowBubble(Framework.Lang.TF("nativePanel.recognized", text)); }
                catch (Exception ex) { Framework.RuntimeLog.Debug("Voice", $"气泡刷新失败: {ex.Message}"); }
            }
            VoiceTextChanged?.Invoke(text);
            VoiceTranscriptChanged?.Invoke(_sessionBuffer.Snapshot());
        }
    }
}
