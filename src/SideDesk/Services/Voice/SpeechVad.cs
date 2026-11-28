using System;

namespace SideDesk.Services.Voice;

/// <summary>
/// 语音活动检测（ADR-0015）：逐帧给出"这一段是不是人声"，供 <see cref="VoiceSegmenter"/>
/// 取代它那个写死的宽带能量阈值。
///
/// <para><b>判据是频谱信噪比，不是"像不像人声"</b>：把一帧分成 <see cref="SpectralBands.BandCount"/>
/// 个频带，与**逐带**噪声底比较，看总能量高出背景多少 dB。</para>
///
/// <para><b>相对现有全局能量阈值的真实改进是"逐带"</b>：<see cref="VoiceSegmenter"/> 只有一个全局
/// <c>_noiseFloor</c>，有色噪声（50Hz 交流哼声、风扇低频轰鸣）会把全局底整体抬高，把语音一起淹掉；
/// 逐带底只在噪声真正存在的那些频带抬高，其余频带仍能检出语音。这在频谱域天然成立，在时域宽带
/// 能量上做不到。</para>
///
/// <para><b>不吹大</b>：它不是"人声特征"型 VAD（那需要模型），稳态宽带噪声下仍会吃力；
/// 它的价值是"在有色的、非平稳的噪声底上比宽带能量稳"。</para>
///
/// <para><b>收敛是安全阀</b>：只有当它**真的观察过背景**（判为非语音的帧数够多）才有权接管判决。
/// 若一开场就连续说话、它从没见过背景，则 <see cref="IsConverged"/> 恒为 false，
/// 分段器全程回落到原来的能量判据——**行为与加它之前完全一致**。</para>
///
/// <para>参数见 <c>tuning.json</c> 的 <c>voice.vad</c> 段（构造时读取一次）。</para>
/// </summary>
public sealed class SpeechVad
{
    /// <summary>是否启用（tuning: voice.vad.enabled）</summary>
    public bool Enabled { get; }

    /// <summary>判为语音所需的频谱信噪比（dB）</summary>
    public double ThresholdDb { get; }

    /// <summary>判为语音后至少保持这么多帧，避免词间停顿被切碎</summary>
    public int HangoverFrames { get; }

    /// <summary>至少观察到这么多"非语音"帧才认为噪声底可用（<see cref="IsConverged"/>）</summary>
    public int ConvergenceFrames { get; }

    /// <summary>噪声底下行速率（遇到更低的带能量时）</summary>
    public double AdaptDown { get; }

    /// <summary>噪声底上行速率（带能量高于当前底时，慢）</summary>
    public double AdaptUp { get; }

    /// <summary>噪声底上限，防止把语音自己学成背景</summary>
    public double NoiseCeiling { get; }

    private const double Eps = 1e-6;

    private readonly SpectralBands _spectral = new();
    private readonly double[] _noise = new double[SpectralBands.BandCount];

    private int _quietFrames;
    private int _hangover;
    private bool _speech;
    private bool _seeded;

    public SpeechVad()
    {
        Enabled = Framework.Tuning.Bool("voice.vad", "enabled", true);
        ThresholdDb = Math.Clamp(Framework.Tuning.Number("voice.vad", "thresholdDb", 6.0), 0.0, 40.0);
        HangoverFrames = Math.Clamp(Framework.Tuning.Int("voice.vad", "hangoverFrames", 4), 0, 50);
        ConvergenceFrames = Math.Clamp(Framework.Tuning.Int("voice.vad", "convergenceFrames", 8), 1, 200);
        AdaptDown = Math.Clamp(Framework.Tuning.Number("voice.vad", "adaptDown", 0.35), 0.01, 1.0);
        AdaptUp = Math.Clamp(Framework.Tuning.Number("voice.vad", "adaptUp", 0.02), 0.001, 1.0);
        NoiseCeiling = Math.Max(1e6, Framework.Tuning.Number("voice.vad", "noiseCeiling", 4e9));
    }

    /// <summary>
    /// 噪声底是否可用。**注意是"判为非语音的帧数"而不是"处理过的帧数"**——
    /// 一开场就说话时它永远不收敛，于是分段器不会把判决权交给一个没见过背景的 VAD。
    /// </summary>
    public bool IsConverged => _quietFrames >= ConvergenceFrames;

    /// <summary>上一帧的判决</summary>
    public bool IsSpeechLastFrame => _speech;

    /// <summary>当前逐带噪声底（降噪共享同一份估计）</summary>
    public ReadOnlySpan<double> NoiseBands => _noise;

    /// <summary>当前逐带能量（上一帧）</summary>
    public ReadOnlySpan<double> SignalBands => _spectral.Bands;

    /// <summary>判定一帧是否为语音。</summary>
    public bool IsSpeech(byte[] pcm, int offset, int count)
    {
        // 关掉时直接返回 true 并**提前退出**：这样 _quietFrames 永不增长，IsConverged 恒为 false，
        // 分段器自然回落到能量判据。（"返回 true" 本身不会影响分段器，因为它只在收敛后才问 VAD。）
        if (!Enabled) { _speech = true; return true; }

        _spectral.Forward(pcm, offset, count);
        var bands = _spectral.Bands;

        // 冷启动：首帧直接当噪声底种子。不定种的话噪声底恒为 0 → 信噪比恒为"无穷大" →
        // 任何输入都被判成语音 → 永不收敛，VAD 等于不存在。（实测：这是最初版本最致命的 bug。）
        // 代价是首帧必然判为"非语音"（信噪比=1），这对 30ms 的一帧而言无所谓。
        if (!_seeded)
        {
            for (int b = 0; b < _noise.Length && b < bands.Length; b++) _noise[b] = bands[b];
            _seeded = true;
        }

        double signal = 0, noise = 0;
        for (int b = 0; b < bands.Length; b++) { signal += bands[b]; noise += _noise[b]; }
        double snrDb = 10.0 * Math.Log10(Math.Max(signal, Eps) / Math.Max(noise, Eps));

        bool raw = snrDb > ThresholdDb;

        if (!raw)
        {
            // 只在非语音帧上更新噪声底（与分段器的旧逻辑同一取舍：语音绝不会被学成背景）
            BandNoise.Update(_noise, bands, AdaptDown, AdaptUp, NoiseCeiling);
            _quietFrames++;
        }

        if (raw) _hangover = HangoverFrames;
        else if (_hangover > 0) _hangover--;

        _speech = raw || _hangover > 0;
        return _speech;
    }

    /// <summary>
    /// 会话边界。**保留已学到的噪声底**（环境通常没变，重学只会让开头一段更脆），
    /// 但把收敛计数与挂起清零——新会话仍要重新观察背景才有权接管。
    /// </summary>
    public void Reset()
    {
        _quietFrames = 0;
        _hangover = 0;
        _speech = false;
        // _seeded 与噪声底都保留：环境通常没变，重新起算只会让开头一段更脆。
        // 收敛计数仍是 0，所以新会话照样要重新观察背景才有权接管。
    }
}
