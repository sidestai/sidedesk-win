namespace SideDesk.Services.Voice;

/// <summary>
/// 一个 PCM 块的回调。**缓冲归源所有** —— 接收方若要跨回调保留，必须自己拷贝
/// （与 <see cref="VoiceSegmenter.Feed"/> 既有纪律一致）。
/// </summary>
internal delegate void AudioBlockHandler(byte[] buffer, int offset, int count);

/// <summary>
/// 采集源（ADR-0016 的 L0 层）：产出**恒为规范格式**的 PCM 块。
///
/// 这是"换采集通路（WASAPI）""手机中继""在线档上行"三条未来需求共同的那条缝 ——
/// 本轮只交付 Mic / Stream 两个实现，WASAPI 留位不做。
///
/// **实现契约**：<see cref="Format"/> 必须是规范格式，否则接收方（<see cref="VoiceFrontEnd"/>）
/// 在构造期就抛。今天 <c>StreamAudioSource</c> 的调用方声明"送来的是 16k"却从不校验 ——
/// 手机中继哪天送来 48k，会**静默识别成乱码**，不报错、不写日志。校验就是为了堵它。
/// </summary>
internal interface IAudioSource : IDisposable
{
    /// <summary>本源产出的格式。必须 <see cref="AudioFormatInfo.IsCanonical"/>。</summary>
    AudioFormatInfo Format { get; }

    /// <summary>开始产出。回调在源自己的线程上（麦克风回调线程 / 泵线程）。</summary>
    void Start(AudioBlockHandler onBlock);

    /// <summary>停止并释放。必须幂等（重复调用不抛）。</summary>
    void Stop();
}
