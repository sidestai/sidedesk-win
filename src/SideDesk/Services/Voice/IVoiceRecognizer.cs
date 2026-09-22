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

    /// <summary>收尾完成（引擎级复位信号）：编排层据此复位 UI 与状态标志</summary>
    event Action? Completed;

    /// <summary>输入音量 [0,1]（帧级；供按钮声波动画，#84）——引擎无力供给时不触发即可</summary>
    event Action<double>? InputLevel;
}
