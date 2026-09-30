using System;
using System.Linq;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 谱减降噪（ADR-0015）。最要紧的一条是**透明性**：噪声底还没学到、或该频带信噪比很高时，
    /// 它必须原样放行——降噪是整条前端里最容易"帮倒忙"的一环，不能让它对不需要降噪的音频动手。
    /// <para>
    /// **本组用例一律显式传 <c>enabledOverride: true</c>**：产品默认已改为关（ADR-0015 §处置），
    /// 而这里测的是**这个实现本身**。不显式开启的话，"透明性"那几条会因为**根本没启动**而通过，
    /// 看着还绿，实际什么都没测——把默认值当隐含前提，是把测试变成摆设的经典方式。
    /// </para>
    /// </summary>
    public class SpeechNoiseSuppressorTests
    {
        private const int FrameBytes = VoiceSegmenter.FrameBytes;

        private static byte[] Tone(int amp, int phase = 0)
        {
            var b = new byte[FrameBytes];
            for (int i = 0; i < FrameBytes / 2; i++)
            {
                short s = (short)(amp * Math.Sin(2 * Math.PI * 440 * (i + phase) / 16000.0));
                b[i * 2] = (byte)(s & 0xFF);
                b[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            return b;
        }

        private static short At(byte[] b, int i) => (short)(b[i * 2] | (b[i * 2 + 1] << 8));

        /// <summary>确定性白噪声的一帧</summary>
        private static byte[] Noise(int amp, uint seed)
        {
            var b = new byte[FrameBytes];
            uint s = seed;
            for (int i = 0; i < FrameBytes / 2; i++)
            {
                s = s * 1664525u + 1013904223u;
                int v = (int)(s >> 16) % (2 * amp + 1) - amp;
                b[i * 2] = (byte)(v & 0xFF);
                b[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }
            return b;
        }

        /// <summary>让降噪先学一段噪声底</summary>
        private static SpeechNoiseSuppressor Learned(int amp = 300, int frames = 60)
        {
            var ns = new SpeechNoiseSuppressor(enabledOverride: true);
            for (int f = 0; f < frames; f++)
            {
                var n = Noise(amp, (uint)(1000 + f));
                ns.Process(n, 0, n.Length, wasSpeech: false);
            }
            return ns;
        }

        // ---------- 透明性 ----------

        [Fact]
        public void 未见过噪声_原样放行()
        {
            var ns = new SpeechNoiseSuppressor(enabledOverride: true);
            var pcm = Tone(8000);
            var before = (byte[])pcm.Clone();

            ns.Process(pcm, 0, pcm.Length, wasSpeech: true);

            for (int i = 0; i < FrameBytes / 2; i++)
                Assert.True(Math.Abs(At(before, i) - At(pcm, i)) <= 2,
                    $"样本 {i} 被改动了：{At(before, i)} → {At(pcm, i)}（此时不该动任何东西）");
        }

        [Fact]
        public void 未见过噪声_增益全为一()
        {
            var ns = new SpeechNoiseSuppressor(enabledOverride: true);
            var pcm = Tone(8000);
            ns.Process(pcm, 0, pcm.Length, wasSpeech: true);
            Assert.All(ns.LastGains.ToArray(), g => Assert.Equal(1.0, g, 6));
        }

        [Fact]
        public void 强语音带_增益接近一()
        {
            var ns = Learned();                       // 先学一段低电平噪声底
            var pcm = Tone(8000);                     // 再来一个响亮音节
            ns.Process(pcm, 0, pcm.Length, wasSpeech: true);

            Assert.True(ns.LastGains.ToArray().Max() > 0.9,
                $"语音所在频带被削了：最大增益仅 {ns.LastGains.ToArray().Max():F2}");
        }

        [Fact]
        public void 静音输入_输出仍是静音()
        {
            var ns = Learned();
            var pcm = new byte[FrameBytes];
            ns.Process(pcm, 0, pcm.Length, wasSpeech: true);
            Assert.All(pcm, x => Assert.Equal(0, x));
        }

        // ---------- 衰减与封顶 ----------

        [Fact]
        public void 噪声帧_各带都被压低()
        {
            // 注意断言只要求"每个带都 < 1"，**不要求都压到封顶**：
            // 维纳增益按后验信噪比算，噪声的瞬时谱方差会让部分带的值高于封顶，这是该算法的
            // 固有性质而不是缺陷。真正的抑制效果由下面那条"能量确实下降"来量。
            var ns = Learned();
            var pcm = Noise(300, 4242u);
            ns.Process(pcm, 0, pcm.Length, wasSpeech: false);

            Assert.All(ns.LastGains.ToArray(), g => Assert.True(g < 1.0, $"噪声带增益 {g:F3} 未低于 1"));
        }

        [Fact]
        public void 信噪比平滑_抑制噪声的逐帧抖动()
        {
            // 音乐噪声的量化：连续噪声帧之间，逐带增益的变化幅度应当被平滑压住
            var ns = Learned();
            var prev = (double[])ns.LastGains.ToArray().Clone();
            double maxJump = 0;
            for (int f = 0; f < 20; f++)
            {
                var pcm = Noise(300, (uint)(7000 + f));
                ns.Process(pcm, 0, pcm.Length, wasSpeech: false);
                var cur = ns.LastGains.ToArray();
                for (int b = 0; b < cur.Length; b++) maxJump = Math.Max(maxJump, Math.Abs(cur[b] - prev[b]));
                prev = cur;
            }
            Assert.True(maxJump < 0.25, $"逐带增益单帧跳变达 {maxJump:F2}，平滑没起作用（会产生音乐噪声）");
        }

        [Fact]
        public void 增益永不低于衰减上限()
        {
            var ns = Learned();
            double floor = Math.Pow(10.0, -ns.MaxAttenuationDb / 20.0);

            for (int f = 0; f < 40; f++)
            {
                var mix = Tone(3000, f * 480);
                ns.Process(mix, 0, mix.Length, wasSpeech: f % 2 == 0);
                Assert.All(ns.LastGains.ToArray(), g => Assert.True(g >= floor - 1e-9,
                    $"增益 {g:F4} 低于封顶 {floor:F4}——保守档被突破了"));
            }
        }

        [Fact]
        public void 增益永不大于一_绝不放大任何东西()
        {
            var ns = Learned(amp: 3000);              // 用一个较高的噪声底
            for (int f = 0; f < 20; f++)
            {
                var quiet = Tone(200, f * 480);
                ns.Process(quiet, 0, quiet.Length, wasSpeech: true);
                Assert.All(ns.LastGains.ToArray(), g => Assert.True(g <= 1.0 + 1e-9,
                    $"增益 {g:F4} > 1：降噪不该放大信号"));
            }
        }

        [Fact]
        public void 噪声被压制_能量确实下降()
        {
            var ns = Learned();
            var pcm = Noise(300, 8888u);
            long before = 0;
            for (int i = 0; i < FrameBytes / 2; i++) before += Math.Abs((int)At(pcm, i));

            ns.Process(pcm, 0, pcm.Length, wasSpeech: false);

            long after = 0;
            for (int i = 0; i < FrameBytes / 2; i++) after += Math.Abs((int)At(pcm, i));
            Assert.True(after < before, $"噪声能量未被压低：{before} → {after}");
        }

        // ---------- 边界 ----------

        [Fact]
        public void 复位_增益回到透明()
        {
            var ns = Learned();
            var pcm = Noise(300, 555u);
            ns.Process(pcm, 0, pcm.Length, wasSpeech: false);
            Assert.True(ns.LastGains.ToArray().Min() < 0.9);

            ns.Reset();
            Assert.All(ns.LastGains.ToArray(), g => Assert.Equal(1.0, g, 6));
        }

        [Fact]
        public void 空帧与短帧_不崩()
        {
            var ns = new SpeechNoiseSuppressor(enabledOverride: true);
            ns.Process(Array.Empty<byte>(), 0, 0, wasSpeech: false);
            ns.Process(new byte[2], 0, 2, wasSpeech: false);
        }

        /// <summary>
        /// 显式开关**优先于 tuning**，两个方向都要成立。
        /// 这条是上面那一整组用例的地基：如果 override 只是被忽略、或者方向反了，
        /// 它们会退化成"因为没启用而通过"。
        /// </summary>
        [Fact]
        public void 显式开关_优先于tuning()
        {
            Assert.True(new SpeechNoiseSuppressor(enabledOverride: true).Enabled);
            Assert.False(new SpeechNoiseSuppressor(enabledOverride: false).Enabled);
        }
    }
}
