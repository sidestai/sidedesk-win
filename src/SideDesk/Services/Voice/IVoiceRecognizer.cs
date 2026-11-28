using System.IO;

namespace SideDesk.Services.Voice;

/// <summary>
/// 语音识别引擎抽象（issue #44）：本地麦克风与外部 PCM 流两条输入路径共用。
/// 结果以"句/段"为粒度增量推送（SentenceRecognized），收尾完成后触发 Completed——
/// 编排层（NativeModePanel 三路径状态机）只依赖本接口，引擎实现可替换（Whisper / SAPI）。
/// </summary>
public interface IVoiceRecognizer : IDisposable
{
    /// <summary>引擎名（whisper / sapi）：日志与设置展示用</summary>
    string Name { get; }

    /// <summary>引擎可用性（SAPI：语音组件是否就绪；Whisper：模型随包预检已在工厂完成，实例即可用）</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// 是否具备流式中间结果能力（ADR-0014）：false 的引擎只走 <see cref="SentenceRecognized"/>，
    /// 永不触发 <see cref="TranscriptChanged"/>。SAPI 档即如此——与它"<c>InputLevel</c> 无力供给则不触发"
    /// 是同一条既有契约。编排层据此决定是按快照刷新还是按句追加。
    /// </summary>
    bool SupportsPartialResults { get; }

    /// <summary>开始识别本地麦克风</summary>
    void StartMic();

    /// <summary>开始识别外部音频流（冻结协议：16kHz/16bit/单声道裸 PCM，无 WAV 头）</summary>
    void StartStream(Stream pcm);

    /// <summary>
    /// 停止并收尾：冲刷在途语音段（最后一句不能丢）→ 异步完成后触发 Completed。
    /// 调用方应 await 本方法以获取包含尾段的完整结果。
    /// </summary>
    Task StopAsync();

    /// <summary>增量识别出的文本（一句/一段一次；会话模式下由编排层累计）</summary>
    event Action<string>? SentenceRecognized;

    /// <summary>
    /// 流式会话快照（ADR-0014）：<c>Text</c> 为本次会话累计全文。
    /// <para><c>SealedLength</c> 之前的字符**在整个会话内逐字不变**（只含已封段的文本，单调不减）；
    /// <c>CommittedLength</c> 之前是"已定稿、可注入"的部分，但**当前段内仍可能被段末的整段权威结果
    /// 替换回退**（有界：永不退到 <c>SealedLength</c> 以下）。要求"永不变动"的消费方用
    /// <c>SealedLength</c>，要"尽早注入"的用 <c>CommittedLength</c>。详见 <see cref="VoiceTranscript"/>。</para>
    /// 仅 <see cref="SupportsPartialResults"/> 为 true 的引擎触发；供不了则不触发。
    /// 与 <see cref="SentenceRecognized"/> 并存而非取代：后者是"整段权威"通道（SAPI 档唯一通道），
    /// 前者是"未定稿尾部可回改"通道。
    /// </summary>
    event Action<VoiceTranscript>? TranscriptChanged;

    /// <summary>收尾完成（引擎级复位信号）：编排层据此复位 UI 与状态标志</summary>
    event Action? Completed;

    /// <summary>输入音量 [0,1]（帧级；供按钮声波动画，#84）——引擎无力供给时不触发即可</summary>
    event Action<double>? InputLevel;
}
