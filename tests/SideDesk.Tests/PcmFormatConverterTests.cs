using System;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 格式转换器（ADR-0016）。两条最要紧的性质：
    /// **恒等必须逐字节相同**（否则"格式收口"变成行为变化），
    /// **不支持的组合必须抛**（否则表现为识别出乱码，比直接失败难查得多）。
    /// </summary>
    public class PcmFormatConverterTests
    {
        private static byte[] Pcm16(short[] samples)
        {
            var b = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                b[i * 2] = (byte)(samples[i] & 0xFF);
                b[i * 2 + 1] = (byte)((samples[i] >> 8) & 0xFF);
            }
            return b;
        }

        private static short At(byte[] b, int i) => (short)(b[i * 2] | (b[i * 2 + 1] << 8));

        private static byte[] Float32(float[] samples)
        {
            var b = new byte[samples.Length * 4];
            Buffer.BlockCopy(samples, 0, b, 0, b.Length);
            return b;
        }

        private static float[] Sine(float freq, int rate, int ms, float amp = 0.6f)
        {
            int n = rate * ms / 1000;
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = amp * (float)Math.Sin(2 * Math.PI * freq * i / rate);
            return a;
        }

        /// <summary>用过零率估基频（不逐样本比对，避开重采样器的相位与群延迟）</summary>
        private static double EstimateHz(byte[] pcm16, int rate)
        {
            int n = pcm16.Length / 2;
            int crossings = 0;
            for (int i = 1; i < n; i++)
            {
                short p = At(pcm16, i - 1), c = At(pcm16, i);
                if ((p < 0 && c >= 0) || (p >= 0 && c < 0)) crossings++;
            }
            return crossings / 2.0 * rate / n;
        }

        // ---------- 恒等 ----------

        [Fact]
        public void 规范格式进_规范格式出_逐字节相同()
        {
            var src = Pcm16(new short[] { 0, 1, -1, 12345, -12345, 32767, -32768 });
            var got = PcmFormatConverter.ToCanonical(src, 0, src.Length, VoiceFormat.Canonical);
            Assert.Equal(src, got);
        }

        // ---------- float32 定标与限幅 ----------

        [Fact]
        public void 浮点定标_边界与钳位()
        {
            var src = new[] { 0f, 1f, -1f, 0.5f, -0.5f, 1.5f, -1.5f, float.NaN, float.PositiveInfinity };
            var dst = new byte[src.Length * 2];
            PcmFormatConverter.FloatToInt16(src, dst);

            Assert.Equal(0, At(dst, 0));
            Assert.Equal(32767, At(dst, 1));
            Assert.Equal(-32768, At(dst, 2));
            Assert.Equal(16384, At(dst, 3));
            Assert.Equal(-16384, At(dst, 4));
            Assert.Equal(32767, At(dst, 5));    // 越界钳位，不回绕
            Assert.Equal(-32768, At(dst, 6));
            Assert.Equal(0, At(dst, 7));        // NaN 归零（转 int 在 .NET 上结果未定义）
            Assert.Equal(0, At(dst, 8));
        }

        // ---------- 降混 ----------

        [Fact]
        public void 降混_同相两声道_幅度不变()
        {
            var l = Sine(440, VoiceFormat.SampleRate, 50, 0.5f);
            var interleaved = new float[l.Length * 2];
            for (int i = 0; i < l.Length; i++) { interleaved[i * 2] = l[i]; interleaved[i * 2 + 1] = l[i]; }

            var dst = new float[l.Length];
            PcmFormatConverter.DownmixToMono(interleaved, 2, dst);

            for (int i = 0; i < l.Length; i++)
                Assert.True(Math.Abs(dst[i] - l[i]) < 1e-6, $"样本 {i}：{dst[i]} != {l[i]}");
        }

        [Fact]
        public void 降混_反相两声道_归零_证明是平均而非取一路()
        {
            var l = Sine(440, VoiceFormat.SampleRate, 50, 0.5f);
            var interleaved = new float[l.Length * 2];
            for (int i = 0; i < l.Length; i++) { interleaved[i * 2] = l[i]; interleaved[i * 2 + 1] = -l[i]; }

            var dst = new float[l.Length];
            PcmFormatConverter.DownmixToMono(interleaved, 2, dst);

            for (int i = 0; i < l.Length; i++)
                Assert.True(Math.Abs(dst[i]) < 1e-6, $"样本 {i} 应为 0，实际 {dst[i]}（若是'取一路'这里会是 ±0.5）");
        }

        // ---------- 重采样 ----------

        [Fact]
        public void 同率重采样_逐字节相同()
        {
            var src = Pcm16(new short[] { 100, -200, 300, -400 });
            var got = PcmFormatConverter.Resample(src, VoiceFormat.SampleRate, VoiceFormat.SampleRate);
            Assert.Equal(src, got);
        }

        [Fact]
        public void 四十八k到十六k_基频保持()
        {
            var src = Pcm16(ToShort(Sine(440, 48000, 300)));
            var got = PcmFormatConverter.Resample(src, 48000, VoiceFormat.SampleRate);

            // 长度约 1/3（允许重采样器边界上的少量偏差）
            double ratio = got.Length / 2.0 / (src.Length / 2.0);
            Assert.True(ratio > 0.30 && ratio < 0.36, $"长度比 {ratio:F3} 应在 1/3 附近");

            double hz = EstimateHz(got, VoiceFormat.SampleRate);
            Assert.True(Math.Abs(hz - 440) / 440 < 0.03, $"重采样后基频 {hz:F1}Hz 偏离 440Hz 超过 3%");
        }

        // ---------- 整链：48k/2ch/float32 → 规范格式 ----------

        [Fact]
        public void 四十八k立体声浮点_归一到规范格式()
        {
            var l = Sine(440, 48000, 200, 0.4f);
            var interleaved = new float[l.Length * 2];
            for (int i = 0; i < l.Length; i++) { interleaved[i * 2] = l[i]; interleaved[i * 2 + 1] = l[i]; }
            var src = Float32(interleaved);
            var from = new AudioFormatInfo(48000, 2, PcmFormatConverter.FormatFloat32);

            var got = PcmFormatConverter.ToCanonical(src, 0, src.Length, from);

            Assert.True(got.Length > 0);
            double hz = EstimateHz(got, VoiceFormat.SampleRate);
            Assert.True(Math.Abs(hz - 440) / 440 < 0.03, $"整链后基频 {hz:F1}Hz 偏离 440Hz 超过 3%");
        }

        // ---------- 拒绝不支持的组合 ----------

        [Fact]
        public void 不支持的位深_抛而不是猜()
        {
            var src = new byte[64];
            var from = new AudioFormatInfo(VoiceFormat.SampleRate, 1, 3);   // 24bit，本仓库不支持
            Assert.Throws<NotSupportedException>(() =>
                PcmFormatConverter.ToCanonical(src, 0, src.Length, from));
        }

        // ---------- 边界 ----------

        [Fact]
        public void 空输入与零长_不崩()
        {
            Assert.Empty(PcmFormatConverter.ToCanonical(Array.Empty<byte>(), 0, 0, VoiceFormat.Canonical));
            Assert.Empty(PcmFormatConverter.Resample(Array.Empty<byte>(), 48000, VoiceFormat.SampleRate));
            PcmFormatConverter.FloatToInt16(ReadOnlySpan<float>.Empty, Span<byte>.Empty);
        }

        private static short[] ToShort(float[] f)
        {
            var s = new short[f.Length];
            for (int i = 0; i < f.Length; i++)
            {
                int v = (int)Math.Round(f[i] * 32768f);
                s[i] = (short)(v > 32767 ? 32767 : (v < -32768 ? -32768 : v));
            }
            return s;
        }
    }
}
