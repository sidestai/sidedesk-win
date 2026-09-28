using System;

namespace SideDesk.Services.Voice;

/// <summary>
/// 谱减降噪（ADR-0015）：逐频带把噪声压下去，语音保留。
///
/// <para><b>保守优先</b>：这是整条前端里最容易"帮倒忙"的一环——削过头会让人声失真、
/// 产生音乐噪声，反而拉高 CER。所以默认档只做**有限衰减**（<see cref="MaxAttenuationDb"/>，
/// 默认 -12 dB 封顶），且只在某频带信噪比确实低时才动手。宁可没降干净，也不能把人声削坏。</para>
///
/// <para><b>透明性是有测试保证的硬要求</b>：噪声底为 0（还没学到）或全带高信噪比时，
/// 增益掩码恒为 1，此时 <see cref="SpectralBands.InverseApply"/> 逐样本精确还原输入——
/// 也就是"不需要降噪的场合它必须完全不存在"。干净环境下不回退，靠的就是这条。</para>
///
/// <para><b>噪声估计只在非语音帧上更新</b>，判决由 <see cref="SpeechVad"/> 给出。
/// 由于降噪在 VAD 上游，用的是**上一帧**的判决（<see cref="Process"/> 的
/// <c>wasSpeech</c> 参数）——一帧延迟的闭环是这类前端的标准做法，不是权宜。</para>
///
/// <para>参数见 <c>tuning.json</c> 的 <c>voice.ns</c> 段（构造时读取一次）。</para>
/// </summary>
public sealed class SpeechNoiseSuppressor
{
    /// <summary>是否启用（tuning: voice.ns.enabled）</summary>
    public bool Enabled { get; }

    /// <summary>单频带最大衰减（dB，正数）。默认 12</summary>
    public double MaxAttenuationDb { get; }

    /// <summary>过减因子：&gt;1 降得更狠但更容易削到人声，默认 1.0（维纳式）</summary>
    public double OverSubtraction { get; }

    private readonly double AdaptDown;
    private readonly double AdaptUp;
    private readonly double NoiseCeiling;
    private readonly double SnrSmooth;
    private readonly double _floorGain;

    private const double Eps = 1e-6;

    private readonly SpectralBands _spectral = new();
    private readonly double[] _noise = new double[SpectralBands.BandCount];
    private readonly double[] _gain = new double[SpectralBands.BandCount];
    private readonly double[] _snr = new double[SpectralBands.BandCount];
    private bool _snrPrimed;

    public SpeechNoiseSuppressor()
    {
        Enabled = Framework.Tuning.Bool("voice.ns", "enabled", true);
        MaxAttenuationDb = Math.Clamp(Framework.Tuning.Number("voice.ns", "maxAttenuationDb", 12.0), 0.0, 60.0);
        OverSubtraction = Math.Clamp(Framework.Tuning.Number("voice.ns", "overSubtraction", 1.0), 0.5, 4.0);
        AdaptDown = Math.Clamp(Framework.Tuning.Number("voice.ns", "adaptDown", 0.35), 0.01, 1.0);
        AdaptUp = Math.Clamp(Framework.Tuning.Number("voice.ns", "adaptUp", 0.02), 0.001, 1.0);
        NoiseCeiling = Math.Max(1e6, Framework.Tuning.Number("voice.ns", "noiseCeiling", 4e9));
        SnrSmooth = Math.Clamp(Framework.Tuning.Number("voice.ns", "snrSmooth", 0.90), 0.0, 0.95);
        _floorGain = Math.Pow(10.0, -MaxAttenuationDb / 20.0);
    }

    /// <summary>上一帧各频带实际使用的增益（供日志与测试观察）</summary>
    public ReadOnlySpan<double> LastGains => _gain;

    /// <summary>
    /// 就地处理一帧 PCM。<paramref name="wasSpeech"/> 是**上一帧**的 VAD 判决——
    /// 为 false 时更新噪声底。
    /// </summary>
    public void Process(byte[] pcm, int offset, int count, bool wasSpeech)
    {
        if (!Enabled || count < 2) return;

        _spectral.Forward(pcm, offset, count);
        var bands = _spectral.Bands;

        if (!wasSpeech) BandNoise.Update(_noise, bands, AdaptDown, AdaptUp, NoiseCeiling);

        bool anyNoise = false;
        for (int b = 0; b < bands.Length; b++)
        {
            double n = _noise[b];
            if (n <= Eps)
            {
                _gain[b] = 1.0;                       // 还没学到噪声：完全透明
                continue;
            }
            anyNoise = true;

            // 逐带后验信噪比的**时域平滑**，两步走：
            //   噪声上：瞬时谱方差很大（同一份噪声不同帧的带能量能差 3 倍），不平滑的话增益会
            //          在 0.25~0.7 之间逐帧乱跳，残余噪声被调制成人耳很敏感的"音乐噪声"；
            //   语音上：snr 本身就很大，平滑后的值一两帧内就冲到高位，**不牺牲起音**。
            double snr = bands[b] / n;
            _snr[b] = _snrPrimed ? _snr[b] * SnrSmooth + snr * (1 - SnrSmooth) : snr;

            double s = Math.Max(_snr[b], Eps);
            double g = (s - OverSubtraction) / s;      // 维纳式：snr=1 → 0，snr→∞ → 1
            if (g < _floorGain) g = _floorGain;        // 保守档：衰减封顶
            _gain[b] = g > 1.0 ? 1.0 : g;
        }
        if (anyNoise) _snrPrimed = true;

        _spectral.InverseApply(_gain, pcm, offset, count);
    }

    /// <summary>
    /// 会话边界。**保留已学到的噪声底**（环境通常没变），只让增益从"透明"重新起算，
    /// 避免会话切换瞬间出现一段被削的声音。
    /// </summary>
    public void Reset()
    {
        for (int b = 0; b < _gain.Length; b++) _gain[b] = 1.0;
        _snrPrimed = false;      // 信噪比平滑要重新起算；噪声底保留
    }
}
