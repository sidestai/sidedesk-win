using System;

namespace SideDesk.Services.Voice;

/// <summary>
/// 麦克风增益归一化（ADR-0014）：把过轻的输入抬到识别器与分段器都舒服的电平上。
///
/// <para><b>为什么需要</b>：产品控制不了用户的麦克风增益。实测一段真人录音语音 RMS 只有
/// -36.9 dBFS（正常应在 -16～-20），后果是双重的：</para>
/// <list type="number">
/// <item><b>分段器被带偏</b>——<see cref="VoiceSegmenter"/> 的判据含一个写死的绝对下限
/// （<c>AbsoluteFloor = 250</c>）。语音 RMS 469 时阈值落在**语音电平内部**，稍轻的音节被当成静音，
/// 段边界切在词中间（症状：句尾掉字、句首重复）。</item>
/// <item><b>模型本身变差</b>——同一段音频只做 +14 dB 数字增益，同一个引擎的 CER 从 18.5% 降到 6.2%。</item>
/// </list>
/// <para>一级增益同时救这两件事。</para>
///
/// <para><b>三条设计约束（都不是可选的）</b>：</para>
/// <list type="bullet">
/// <item><b>增益必须慢变</b>：分段器靠能量对比找语音起点/终点。若做逐帧或快速 AGC，
/// 语音与静音的电平差会被抹平，分段直接失效。所以电平估计用长时常数（约 2 秒）跟踪。</item>
/// <item><b>只放大，不衰减</b>：增益下限固定 1.0。这样电平本来就正常的麦克风原样通过——
/// 既不会引入新的削顶，也不会让"本来好用的人"因为这次改动而变差。</item>
/// <item><b>只在像语音的块上更新电平估计</b>：否则底噪会把估计拉低、进而把底噪也放大，
/// 最后整条音频都越过分段阈值，变成"处处是语音"。</item>
/// </list>
///
/// <para><b>施加增益后做硬限幅</b>：宁可削顶，也绝不让样本回绕（16 位回绕会把一个响亮的音节
/// 变成刺耳的噪声，比削顶难听得多的同时也更难识别）。</para>
///
/// <para>参数在 <c>tuning.json</c> 的 <c>voice.gain</c> 段（改文件即生效；本类在构造时读取一次，
/// 改完下次会话生效）。</para>
/// </summary>
public sealed class MicGainNormalizer
{
    /// <summary>是否启用（tuning: voice.gain.enabled）</summary>
    public bool Enabled { get; }

    /// <summary>目标语音 RMS（16bit 满量程 32768）。2000 ≈ -24 dBFS——分段器阈值与模型都舒服的区间</summary>
    public double TargetRms { get; }

    /// <summary>最大放大倍数（18 dB）。够救实测那类偏轻的麦克风，又不至于把底噪推过分段阈值</summary>
    public double MaxGain { get; }

    /// <summary>低于此 RMS 的块视为静音/底噪，不参与电平估计</summary>
    public double SpeechFloor { get; }

    /// <summary>
    /// 电平估计的更新率，**按每 100ms 定义**（约 2 秒时常数）。运行时会按实际块长折算，
    /// 因此与调用方的分块方式无关。
    /// </summary>
    public double AdaptRate { get; }

    /// <summary>块长折算的基准（秒）：<see cref="AdaptRate"/> 以此为参照</summary>
    private const double ReferenceBlockSeconds = 0.1;

    /// <summary>起搏窗口（秒）：攒够这么久的音频才定初值，避免被单个短块的口径带偏</summary>
    private const double PrimeWindowSeconds = 0.1;

    /// <summary>每秒样本数（16k 单声道固定；仅用于把块长折算成时间）</summary>
    private const int SampleRate = 16000;

    private double _level;        // 平滑后的输入语音电平
    private double _gain = 1.0;
    private bool _primed;
    private double _primeSum;     // 定初值前的累计能量（与 _primeSamples 一起构成"起搏窗口"）
    private int _primeSamples;

    /// <summary>当前增益（供日志与测试观察）</summary>
    public double CurrentGain => _gain;

    public MicGainNormalizer()
    {
        Enabled = Framework.Tuning.Bool("voice.gain", "enabled", true);
        TargetRms = Framework.Tuning.Number("voice.gain", "targetRms", 2000);
        MaxGain = Math.Max(1.0, Framework.Tuning.Number("voice.gain", "maxGain", 8.0));
        SpeechFloor = Math.Max(1.0, Framework.Tuning.Number("voice.gain", "speechFloor", 40));
        AdaptRate = Math.Clamp(Framework.Tuning.Number("voice.gain", "adaptRate", 0.05), 0.001, 1.0);
    }

    /// <summary>会话边界：重新起算（保留已学到的电平，下一块立即回到正确增益）。</summary>
    public void Reset()
    {
        _primed = false;
        _gain = 1.0;
        _primeSum = 0;
        _primeSamples = 0;
    }

    /// <summary>
    /// 原地处理一个 PCM16 块（音频线程调用）。不做任何分配。
    /// </summary>
    public void Process(byte[] buffer, int offset, int count)
    {
        if (!Enabled || buffer == null) return;
        int samples = count / 2;
        if (samples <= 0) return;

        // ① 块内 RMS —— 一次遍历，无分配
        double sum = 0;
        for (int i = 0; i < samples; i++)
        {
            int idx = offset + i * 2;
            short s = (short)(buffer[idx] | (buffer[idx + 1] << 8));
            sum += (double)s * s;
        }
        double rms = Math.Sqrt(sum / samples);

        // 块长折算成时间：**所有自适应速率都必须按时间而不是按调用次数**。
        // 最初按次数算，结果同一段音频喂 100ms 块（应用里麦克风回调的块长）与喂 10ms 块
        // 得到完全不同的行为——10ms 下时常数缩到 0.2 秒，_level 跟着音节间隙上下跳，
        // 安静段一路漂到噪声电平、增益顶到上限，而**真正需要放大的语音段反而停在 1.0 倍**。
        double dt = samples / (double)SampleRate;
        double ratio = dt / ReferenceBlockSeconds;
        double adaptAlpha = 1.0 - Math.Pow(1.0 - AdaptRate, ratio);
        double risePerBlock = Math.Pow(1.2, ratio);
        double fallPerBlock = Math.Pow(0.5, ratio);

        // ② 只有像语音的块才更新电平估计（见类注释约束 3）
        if (rms >= SpeechFloor)
        {
            if (!_primed)
            {
                // 起搏：先攒够 PrimeWindowSeconds 的音频再定初值。用单个短块定初值会被那一个块的
                // 口径带偏（实测 10ms 块下就是这样把增益钉死的）。
                _primeSum += sum;
                _primeSamples += samples;
                if (_primeSamples >= PrimeWindowSeconds * SampleRate)
                {
                    _level = Math.Sqrt(_primeSum / _primeSamples);
                    _primed = true;
                    _gain = Math.Clamp(TargetRms / Math.Max(_level, 1.0), 1.0, MaxGain);
                }
            }
            else
            {
                _level = _level * (1 - adaptAlpha) + rms * adaptAlpha;
                double desired = Math.Clamp(TargetRms / Math.Max(_level, 1.0), 1.0, MaxGain);
                // 增益缓变：升得慢（避免把噪声一起缓慢抬起来），降得快（突然变响时立刻收手）
                _gain = desired > _gain
                    ? Math.Min(desired, _gain * risePerBlock)
                    : Math.Max(desired, _gain * fallPerBlock);
            }
        }

        if (_gain <= 1.0001) return;   // 无需放大：连一遍拷贝都省掉

        // ③ 施加增益 + 硬限幅
        for (int i = 0; i < samples; i++)
        {
            int idx = offset + i * 2;
            short s = (short)(buffer[idx] | (buffer[idx + 1] << 8));
            int v = (int)Math.Round(s * _gain);
            if (v > 32767) v = 32767;
            else if (v < -32768) v = -32768;
            buffer[idx] = (byte)(v & 0xFF);
            buffer[idx + 1] = (byte)((v >> 8) & 0xFF);
        }
    }
}
