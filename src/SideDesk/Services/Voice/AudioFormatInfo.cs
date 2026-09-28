namespace SideDesk.Services.Voice;

/// <summary>
/// **规范音频格式的唯一引用点**（ADR-0016）。
///
/// 本类之前，"16kHz/16bit/单声道"这条冻结协议只写在注释里
/// （<see cref="IVoiceRecognizer.StartStream"/> 的那句），实际散落成十余处裸字面量：
/// `new WaveFormat(16000, 16, 1)`、`new SpeechAudioFormatInfo(16000, …)`、
/// `BitConverter.ToInt16` + `/ 32768f`、`16000 * 2 * FrameMs / 1000` …
/// 注释挡不住复制粘贴，所以新代码一律引用本类。
///
/// **帧常量刻意沿用 <see cref="VoiceSegmenter"/> 里的定义**，而不是反过来把它搬到这里：
/// 分段器承载全部既有护栏测试（`VoiceSegmenterTests` 等六组），
/// Phase 1 的验收标准之一是它**零行变更**。把 `SampleRate` 反向定义过去会破坏那条证明，
/// 而收益只是形式上的对称。**定义留在原地，引用集中到此处。**
/// </summary>
public static class VoiceFormat
{
    /// <summary>采样率（Hz）。16k 是语音识别的事实标准：覆盖 300–3400Hz 语音频段，且是各引擎的默认输入</summary>
    public const int SampleRate = 16000;

    /// <summary>声道数。桌面语音输入是单人近讲，单声道足够且省一半上行</summary>
    public const int Channels = 1;

    /// <summary>每样本字节数。PCM16 小端</summary>
    public const int BytesPerSample = 2;

    /// <summary>帧长（毫秒）—— 定义在 <see cref="VoiceSegmenter"/>，此处只做引用</summary>
    public const int FrameMs = VoiceSegmenter.FrameMs;

    /// <summary>每帧字节数（960 = 30ms @16k/16bit/mono）—— 同上</summary>
    public const int FrameBytes = VoiceSegmenter.FrameBytes;

    /// <summary>规范格式的运行期描述</summary>
    public static AudioFormatInfo Canonical => new(SampleRate, Channels, BytesPerSample);
}

/// <summary>
/// 音频格式的运行期描述（ADR-0016）。用在所有格式边界上：
/// <see cref="IAudioSource.Format"/> 强制声明它，<see cref="PcmFormatConverter"/> 按它转换，
/// 校验不通过就抛 —— 这样"格式假设"才有类型级的落点，不再只是注释。
/// <para>
/// **不要登记进 `docs/registry.json`**：`tools/check-registry.ps1` 的服务正则只收 `class`，
/// 登记一个 `record struct` 会立刻触发"注册表有而代码无"的孤儿检测。
/// </para>
/// </summary>
public readonly record struct AudioFormatInfo(int SampleRate, int Channels, int BytesPerSample)
{
    /// <summary>是否就是本仓库的规范格式（16k/单声道/PCM16）</summary>
    public bool IsCanonical =>
        SampleRate == VoiceFormat.SampleRate &&
        Channels == VoiceFormat.Channels &&
        BytesPerSample == VoiceFormat.BytesPerSample;

    /// <summary>本格式下 <paramref name="ms"/> 毫秒对应的字节数</summary>
    public int FrameBytes(int ms) => SampleRate * BytesPerSample * Channels * ms / 1000;

    public override string ToString() => $"{SampleRate}Hz/{Channels}ch/{BytesPerSample * 8}bit";
}
