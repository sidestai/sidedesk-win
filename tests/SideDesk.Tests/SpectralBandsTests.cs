using System;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 频谱层（ADR-0015）。最要紧的一条是**往返精确性**：增益全为 1 时必须逐样本还原输入，
    /// 这是降噪"干净环境下完全透明"的底层保证——它坏了，降噪就会在所有场合都动音频。
    /// </summary>
    public class SpectralBandsTests
    {
        private const int FrameBytes = VoiceSegmenter.FrameBytes;   // 960 = 480 样本

        /// <summary>440Hz 正弦帧（与分段器测试同一套信号，便于互相对照）</summary>
        private static byte[] Tone(int amp, int frames = 1)
        {
            var b = new byte[FrameBytes * frames];
            int n = FrameBytes / 2 * frames;
            for (int i = 0; i < n; i++)
            {
                short s = (short)(amp * Math.Sin(2 * Math.PI * 440 * i / 16000.0));
                b[i * 2] = (byte)(s & 0xFF);
                b[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            return b;
        }

        private static short At(byte[] b, int i) => (short)(b[i * 2] | (b[i * 2 + 1] << 8));

        [Fact]
        public void 增益全一_逐样本还原输入()
        {
            var s = new SpectralBands();
            var pcm = Tone(8000);
            var before = (byte[])pcm.Clone();

            s.Forward(pcm, 0, pcm.Length);
            var gains = new double[SpectralBands.BandCount];
            Array.Fill(gains, 1.0);
            s.InverseApply(gains, pcm, 0, pcm.Length);

            for (int i = 0; i < FrameBytes / 2; i++)
                Assert.True(Math.Abs(At(before, i) - At(pcm, i)) <= 2,
                    $"样本 {i} 往返误差过大：{At(before, i)} → {At(pcm, i)}");
        }

        [Fact]
        public void 静音帧_能量为零()
        {
            var s = new SpectralBands();
            var pcm = new byte[FrameBytes];
            s.Forward(pcm, 0, pcm.Length);
            Assert.All(s.Bands.ToArray(), b => Assert.True(b < 1e-6, $"静音帧频带能量应为 0，实际 {b}"));
        }

        [Fact]
        public void 纯音_能量集中在低频带而不散落全带()
        {
            var s = new SpectralBands();
            var pcm = Tone(8000);
            s.Forward(pcm, 0, pcm.Length);
            var bands = s.Bands.ToArray();

            int peak = 0;
            for (int b = 1; b < bands.Length; b++) if (bands[b] > bands[peak]) peak = b;

            double total = 0; foreach (var v in bands) total += v;
            // 440Hz 是低频，峰值必须落在靠前的带里（矩形窗有泄漏，但不至于跑到高频）
            Assert.True(peak <= 6, $"440Hz 的峰值落在了第 {peak} 带，偏高");
            Assert.True(bands[peak] / total > 0.3, $"峰值带占比仅 {bands[peak] / total:P0}，能量过于分散");
        }

        [Fact]
        public void 静音帧_增益全一不产生任何噪声()
        {
            var s = new SpectralBands();
            var pcm = new byte[FrameBytes];
            s.Forward(pcm, 0, pcm.Length);
            var gains = new double[SpectralBands.BandCount];
            Array.Fill(gains, 1.0);
            s.InverseApply(gains, pcm, 0, pcm.Length);
            Assert.All(pcm, x => Assert.Equal(0, x));
        }

        [Fact]
        public void 均匀衰减_输出等于输入乘以该增益()
        {
            // 这条是"频谱必须共轭对称"的回归：NAudio 是全复数 FFT，只给前半 bin 乘增益会破坏对称性，
            // 逆变换出来的信号会被**放大**而不是衰减（实测放大 26 倍并削顶）。
            // 透传测试（增益全为 1）抓不到它——乘不乘都一样，所以必须用非 1 的增益来测。
            var s = new SpectralBands();
            var pcm = Tone(8000);
            var before = (byte[])pcm.Clone();

            s.Forward(pcm, 0, pcm.Length);
            var gains = new double[SpectralBands.BandCount];
            Array.Fill(gains, 0.5);
            s.InverseApply(gains, pcm, 0, pcm.Length);

            for (int i = 0; i < FrameBytes / 2; i++)
            {
                double expect = At(before, i) * 0.5;
                Assert.True(Math.Abs(At(pcm, i) - expect) <= 3,
                    $"样本 {i}：期望 {expect:F0}，实际 {At(pcm, i)}（频谱对称性被破坏会导致乱值甚至放大）");
            }
        }

        [Fact]
        public void 非均匀增益_能量绝不增加()
        {
            // 断言的是**能量（RMS）而非峰值**：频谱被改动后时域出现少量过冲是正常的（Gibbs 现象），
            // 但由 Parseval，每个 bin 乘上 ≤1 的增益后总能量只可能减不可能增——那才是"绝不放大"的正解。
            var s = new SpectralBands();
            var pcm = Tone(8000);
            double inRms = 0;
            for (int i = 0; i < FrameBytes / 2; i++) inRms += (double)At(pcm, i) * At(pcm, i);
            inRms = Math.Sqrt(inRms / (FrameBytes / 2));

            s.Forward(pcm, 0, pcm.Length);
            var gains = new double[SpectralBands.BandCount];
            for (int b = 0; b < gains.Length; b++) gains[b] = b % 3 == 0 ? 1.0 : 0.25;   // 高低相间
            s.InverseApply(gains, pcm, 0, pcm.Length);

            double outRms = 0;
            for (int i = 0; i < FrameBytes / 2; i++) outRms += (double)At(pcm, i) * At(pcm, i);
            outRms = Math.Sqrt(outRms / (FrameBytes / 2));

            Assert.True(outRms <= inRms * 1.02, $"RMS 从 {inRms:F0} 涨到 {outRms:F0}——衰减不该让能量增加");
        }

        [Fact]
        public void 频带布局_边界单调且覆盖到奈奎斯特()
        {
            int prev = -1;
            for (int b = 0; b < SpectralBands.BandCount; b++)
            {
                Assert.True(SpectralBands.BandLowBin(b) > prev, $"第 {b} 带起点未递增");
                Assert.True(SpectralBands.BandHighBin(b) > SpectralBands.BandLowBin(b), $"第 {b} 带宽度为 0");
                prev = SpectralBands.BandLowBin(b);
            }
            Assert.Equal(SpectralBands.FftSize / 2, SpectralBands.BandHighBin(SpectralBands.BandCount - 1));
        }

        [Fact]
        public void 不足一帧的输入_其余补零不崩()
        {
            var s = new SpectralBands();
            var pcm = Tone(8000);
            s.Forward(pcm, 0, 400);          // 只给 200 个样本
            Assert.All(s.Bands.ToArray(), b => Assert.True(b >= 0));
        }
    }
}
