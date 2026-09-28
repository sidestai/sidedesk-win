using System;
using System.Collections.Generic;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SideDesk.Services.Voice;

/// <summary>
/// 音频格式转换器（ADR-0016 的 L1）：把**任意外部格式**归一到规范格式
/// （<see cref="VoiceFormat.Canonical"/>：16kHz / 单声道 / PCM16 小端）。
///
/// **为什么需要它**：本仓库此前**零重采样代码** —— `16k/16bit/mono` 是**假设**不是转换，
/// 靠 `WaveInEvent.WaveFormat` 声明。这在 WinMM 下侥幸成立（直接向设备请求该格式），
/// 但换 WASAPI（端点给 48k/2ch/float32）或接在线 ASR（服务要的格式由服务定）时立刻撞墙。
///
/// **它不做的事**：不猜。不支持的组合抛 <see cref="NotSupportedException"/>，
/// 而不是"尽力而为地"产出一段听起来像音频的东西 —— 那会表现为**识别出乱码文本**，
/// 比直接失败难查得多。
///
/// 重采样用 NAudio 的 <see cref="WdlResamplingSampleProvider"/>（WDL 多相滤波）：
/// 它在 `NAudio.Core` 里，随现有 `NAudio` 2.4.0 传递引用进来，**零新增依赖**
/// （与 <c>SpectralBands</c> 用 `NAudio.Dsp` 是同一个模式）。
/// </summary>
public static class PcmFormatConverter
{
    /// <summary>整数样本（PCM16 小端）</summary>
    public const int FormatPcm16 = 2;

    /// <summary>浮点样本（IEEE float32，归一化到 [-1,1]）</summary>
    public const int FormatFloat32 = 4;

    /// <summary>
    /// 从 <paramref name="from"/> 描述的格式归一到规范格式。
    /// <para>
    /// **恒等是硬要求**：输入已是规范格式时返回**逐字节相同**的副本，
    /// 不做任何解码-编码往返 —— 那会引入一次无谓的量化，也让"格式收口"变成行为变化。
    /// </para>
    /// </summary>
    public static byte[] ToCanonical(byte[] src, int offset, int count, AudioFormatInfo from)
    {
        if (from.IsCanonical)
        {
            var copy = new byte[count];
            Array.Copy(src, offset, copy, 0, count);
            return copy;
        }

        if (from.BytesPerSample != FormatPcm16 && from.BytesPerSample != FormatFloat32)
            throw new NotSupportedException($"不支持的位深：{from.BytesPerSample * 8}bit（只支持 16bit 整数与 32bit 浮点）");

        int frames = count / (from.BytesPerSample * from.Channels);
        if (frames <= 0) return Array.Empty<byte>();

        // ① 解码 + 降混到单声道 float
        var mono = new float[frames];
        DecodeToMono(src, offset, frames, from, mono);

        // ② 重采样（若需要）
        if (from.SampleRate != VoiceFormat.SampleRate)
        {
            var resampled = ResampleFloat(mono, from.SampleRate, VoiceFormat.SampleRate);
            mono = resampled;
        }

        // ③ 编码回 PCM16
        var dst = new byte[mono.Length * FormatPcm16];
        FloatToInt16(mono, dst);
        return dst;
    }

    /// <summary>
    /// float32（[-1,1]）→ PCM16 小端。
    /// 定标与限幅集中在这一处：`+1.0` → 32767、`-1.0` → -32768、越界**钳位不回绕**、
    /// NaN/Inf 归零（回绕会产出爆破音，NaN 转 int 在 .NET 上是未定义结果）。
    /// 与 <c>MicGainNormalizer</c> 里既有的限幅策略保持一致。
    /// </summary>
    public static void FloatToInt16(ReadOnlySpan<float> src, Span<byte> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            float v = src[i];
            int s;
            if (float.IsNaN(v) || float.IsInfinity(v)) s = 0;
            else
            {
                int r = (int)Math.Round(v * 32768f);
                s = r > 32767 ? 32767 : (r < -32768 ? -32768 : r);
            }
            dst[i * 2] = (byte)(s & 0xFF);
            dst[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
    }

    /// <summary>
    /// 多声道 → 单声道：**等权平均**，不是"只取一路"。
    /// 反相的双声道信号平均后为零、只取一路则原样保留 —— 测试用这一点区分两种实现。
    /// </summary>
    public static void DownmixToMono(ReadOnlySpan<float> src, int channels, Span<float> dst)
    {
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (channels == 1)
        {
            src.Slice(0, Math.Min(src.Length, dst.Length)).CopyTo(dst);
            return;
        }
        int frames = Math.Min(src.Length / channels, dst.Length);
        for (int f = 0; f < frames; f++)
        {
            float acc = 0f;
            for (int c = 0; c < channels; c++) acc += src[f * channels + c];
            dst[f] = acc / channels;
        }
    }

    /// <summary>
    /// 采样率转换（PCM16 小端单声道进出）。同率时返回副本、不做任何处理。
    /// </summary>
    public static byte[] Resample(byte[] src, int fromRate, int toRate)
    {
        if (fromRate == toRate)
        {
            var copy = new byte[src.Length];
            Array.Copy(src, copy, src.Length);
            return copy;
        }
        if (src.Length < 2) return Array.Empty<byte>();

        var floats = new float[src.Length / 2];
        for (int i = 0; i < floats.Length; i++)
            floats[i] = (short)(src[i * 2] | (src[i * 2 + 1] << 8)) / 32768f;

        var outF = ResampleFloat(floats, fromRate, toRate);
        var dst = new byte[outF.Length * 2];
        FloatToInt16(outF, dst);
        return dst;
    }

    // ---------- 内部 ----------

    private static void DecodeToMono(byte[] src, int offset, int frames, AudioFormatInfo from, float[] mono)
    {
        int stride = from.BytesPerSample * from.Channels;
        for (int f = 0; f < frames; f++)
        {
            float acc = 0f;
            for (int c = 0; c < from.Channels; c++)
            {
                int p = offset + f * stride + c * from.BytesPerSample;
                acc += from.BytesPerSample == FormatFloat32
                    ? BitConverter.ToSingle(src, p)
                    : (short)(src[p] | (src[p + 1] << 8)) / 32768f;
            }
            mono[f] = acc / from.Channels;
        }
    }

    private static float[] ResampleFloat(float[] src, int fromRate, int toRate)
    {
        var provider = new WdlResamplingSampleProvider(new FloatArrayProvider(src, fromRate), toRate);
        var sink = new List<float>(src.Length * toRate / Math.Max(fromRate, 1) + 16);
        var buf = new float[4096];
        try
        {
            int n;
            while ((n = provider.Read(buf, 0, buf.Length)) > 0)
                for (int i = 0; i < n; i++) sink.Add(buf[i]);
        }
        finally
        {
            (provider as IDisposable)?.Dispose();
        }
        return sink.ToArray();
    }

    /// <summary>把一段单声道 float 当作 <see cref="ISampleProvider"/> 喂给 NAudio 的重采样器</summary>
    private sealed class FloatArrayProvider : ISampleProvider
    {
        private readonly float[] _data;
        private int _pos;

        public FloatArrayProvider(float[] data, int rate)
        {
            _data = data;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _data.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(_data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
    }
}
