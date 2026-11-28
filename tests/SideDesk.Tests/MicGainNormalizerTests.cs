using System;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 麦克风增益归一化（ADR-0014）。重点是**不该动的时候一个字节都别动**——
    /// 电平正常的麦克风是绝大多数，这次改动不能让他们变差。
    /// </summary>
    public class MicGainNormalizerTests
    {
        /// <summary>造一段恒幅 PCM16（单声道）。</summary>
        private static byte[] Pcm(short amplitude, int samples = 1600)
        {
            var b = new byte[samples * 2];
            for (int i = 0; i < samples; i++)
            {
                b[i * 2] = (byte)(amplitude & 0xFF);
                b[i * 2 + 1] = (byte)((amplitude >> 8) & 0xFF);
            }
            return b;
        }

        private static short At(byte[] b, int i) => (short)(b[i * 2] | (b[i * 2 + 1] << 8));

        // ---------- 不该动的时候不动 ----------

        [Fact]
        public void 数字静音_一个字节都不改()
        {
            var n = new MicGainNormalizer();
            var b = Pcm(0);
            n.Process(b, 0, b.Length);
            Assert.All(b, x => Assert.Equal(0, x));
            Assert.Equal(1.0, n.CurrentGain);
        }

        [Fact]
        public void 电平正常的输入_原样通过()
        {
            var n = new MicGainNormalizer();
            var b = Pcm(2000);                     // RMS 2000 = 目标值
            var before = (byte[])b.Clone();
            n.Process(b, 0, b.Length);
            Assert.Equal(before, b);
            Assert.Equal(1.0, n.CurrentGain);
        }

        [Fact]
        public void 偏响的输入_不衰减()
        {
            var n = new MicGainNormalizer();
            var b = Pcm(9000);
            var before = (byte[])b.Clone();
            n.Process(b, 0, b.Length);
            Assert.Equal(before, b);               // 下限固定 1.0：只放大不衰减
        }

        // ---------- 该放大的时候放大 ----------

        [Fact]
        public void 过轻的语音_被抬到目标电平()
        {
            var n = new MicGainNormalizer();
            var b = Pcm(400);                      // 实测那类偏轻的麦克风
            n.Process(b, 0, b.Length);
            Assert.True(n.CurrentGain > 1.0, "偏轻的输入应当被放大");
            Assert.InRange(At(b, 0), 1900, 2100);  // 400 × 5 ≈ 2000
        }

        [Fact]
        public void 首块就到位_不慢爬()
        {
            var n = new MicGainNormalizer();
            var b = Pcm(400);
            n.Process(b, 0, b.Length);             // 第一块就应到目标，否则句首正是电平不足的那一段
            Assert.InRange(n.CurrentGain, 4.5, 5.5);
        }

        [Fact]
        public void 放大不超过上限()
        {
            var n = new MicGainNormalizer();
            var b = Pcm(60);                       // 极轻
            n.Process(b, 0, b.Length);
            Assert.True(n.CurrentGain <= 8.0 + 1e-6, $"增益 {n.CurrentGain} 超过上限");
        }

        [Fact]
        public void 块内动态_保持比例()
        {
            // 同一块内两个不同幅度，应被同一个增益整体放大（比例不变）——
            // 这是"不破坏分段器依赖的能量对比"的直接体现
            var n = new MicGainNormalizer();
            var b = Pcm(0, 1600);
            for (int i = 0; i < 800; i++) { b[i * 2] = (byte)(200 & 0xFF); b[i * 2 + 1] = (byte)((200 >> 8) & 0xFF); }
            for (int i = 800; i < 1600; i++) { b[i * 2] = (byte)(400 & 0xFF); b[i * 2 + 1] = (byte)((400 >> 8) & 0xFF); }

            n.Process(b, 0, b.Length);

            double ratio = (double)At(b, 900) / At(b, 100);
            Assert.InRange(ratio, 1.95, 2.05);
        }

        // ---------- 限幅与安全 ----------

        [Fact]
        public void 放大会削顶_而不回绕成噪声()
        {
            // 低 RMS 但含一个尖峰：增益后必然溢出。必须饱和到 ±32767，不能回绕成反向大数
            var n = new MicGainNormalizer();
            var b = Pcm(100);
            b[0] = 0x30; b[1] = 0x75;              // 30000
            n.Process(b, 0, b.Length);
            Assert.Equal(32767, At(b, 0));
        }

        [Fact]
        public void 静音块不更新电平估计_底噪不会被放大()
        {
            // 先让估计落到一个偏轻的语音上，再喂一串低电平底噪：
            // 底噪低于 speechFloor，不该参与估计，增益也不该继续往上抬
            var n = new MicGainNormalizer();
            var speech = Pcm(400);
            n.Process(speech, 0, speech.Length);
            double g1 = n.CurrentGain;

            for (int k = 0; k < 20; k++)
            {
                var noise = Pcm(20);               // 低于 speechFloor(40)
                n.Process(noise, 0, noise.Length);
            }
            Assert.Equal(g1, n.CurrentGain, 3);
        }

        [Fact]
        public void 偏移处理_只动指定区间()
        {
            var n = new MicGainNormalizer();
            var b = new byte[3200];
            // 前半段留 0，后半段放偏轻语音
            var speech = Pcm(400, 800);
            Array.Copy(speech, 0, b, 1600, speech.Length);

            n.Process(b, 1600, speech.Length);

            for (int i = 0; i < 1600; i++) Assert.Equal(0, b[i]);   // 前半段纹丝不动
            Assert.True(At(b, 800 + 0) > 0 || At(b, 800) != 0);
        }

        [Fact]
        public void 自适应与分块方式无关()
        {
            // 回归：最初的自适应速率按"每次调用"算，于是同一段音频喂 100ms 块与喂 10ms 块
            // 行为完全不同——10ms 下时常数缩到 0.2 秒，安静段把 _level 拖到噪声电平、增益顶到上限，
            // 而真正需要放大的语音段反而停在 1.0 倍。修法是把速率按块时长折算。
            var signal = Pcm(0, 32000);          // 2 秒
            for (int i = 0; i < 32000; i++)
            {
                // 类语音：每 1600 样本（100ms）里 80% 强、20% 弱
                short v = (i % 1600) < 1280 ? (short)500 : (short)60;
                signal[i * 2] = (byte)(v & 0xFF);
                signal[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }

            double GainFor(int chunk)
            {
                var n = new MicGainNormalizer();
                var work = (byte[])signal.Clone();
                for (int i = 0; i < work.Length; i += chunk)
                    n.Process(work, i, Math.Min(chunk, work.Length - i));
                return n.CurrentGain;
            }

            double gBig = GainFor(3200);         // 100ms 块（应用里麦克风回调的块长）
            double gSmall = GainFor(320);        // 10ms 块（实时喂入时的块长）

            Assert.True(Math.Abs(gBig - gSmall) < 0.5,
                $"块长 3200 得增益 {gBig:F2}，块长 320 得 {gSmall:F2}——自适应仍在按调用次数而非时间");
        }

        [Fact]
        public void 空块与奇数长度_不崩()
        {
            var n = new MicGainNormalizer();
            n.Process(Array.Empty<byte>(), 0, 0);
            n.Process(new byte[3], 0, 3);
            Assert.Equal(1.0, n.CurrentGain);
        }

        [Fact]
        public void 会话复位_保留已学电平但立即到位()
        {
            var n = new MicGainNormalizer();
            var b1 = Pcm(400);
            n.Process(b1, 0, b1.Length);
            double g = n.CurrentGain;

            n.Reset();
            Assert.Equal(1.0, n.CurrentGain);

            var b2 = Pcm(400);
            n.Process(b2, 0, b2.Length);
            Assert.InRange(n.CurrentGain, g - 0.01, g + 0.01);   // 第二块就回到正确增益
        }
    }
}
