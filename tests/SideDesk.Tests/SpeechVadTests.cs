using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 语音活动检测（ADR-0015）。
    ///
    /// <para><b>测试信号的选择本身就是一条结论</b>：这个 VAD 的判据是"频谱能量显著高于逐带噪声底"，
    /// 因此**稳态纯音会被判成非语音**——稳态信号就是背景，这是正确行为不是缺陷。真实语音靠的是
    /// 音节起伏（浊音帧强、过渡帧弱），所以测试用带音节调制的类语音信号，而不是分段器测试里那种
    /// 恒定正弦。</para>
    ///
    /// <para>两条最要紧的性质：① 低电平语音也能判出来（实测录音语音 RMS 只有 469，这是加 VAD 的直接动因）；
    /// ② 没见过背景就不许收敛（安全阀）。</para>
    /// </summary>
    public class SpeechVadTests
    {
        private const int FrameBytes = VoiceSegmenter.FrameBytes;

        /// <summary>恒定正弦的一帧</summary>
        private static byte[] ToneFrame(int amp, int phase)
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

        /// <summary>类语音：每 5 帧里 4 帧强、1 帧弱（模拟音节与过渡），整体幅度按 <paramref name="amp"/></summary>
        private static IEnumerable<byte[]> SpeechLike(int amp, int frames)
        {
            for (int f = 0; f < frames; f++)
                yield return ToneFrame(f % 5 == 4 ? Math.Max(1, amp / 8) : amp, f * 480);
        }

        private static IEnumerable<byte[]> Silence(int frames)
        {
            for (int f = 0; f < frames; f++) yield return new byte[FrameBytes];
        }

        /// <summary>确定性白噪声（固定种子 LCG，可复现）</summary>
        private static IEnumerable<byte[]> Noise(int amp, int frames, uint seed = 12345u)
        {
            uint s = seed;
            for (int f = 0; f < frames; f++)
            {
                var b = new byte[FrameBytes];
                for (int i = 0; i < FrameBytes / 2; i++)
                {
                    s = s * 1664525u + 1013904223u;
                    int v = (int)(s >> 16) % (2 * amp + 1) - amp;
                    b[i * 2] = (byte)(v & 0xFF);
                    b[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                }
                yield return b;
            }
        }

        private static bool Feed(SpeechVad vad, byte[] frame) => vad.IsSpeech(frame, 0, frame.Length);

        /// <summary>跑一批帧，返回最后一次判决</summary>
        private static bool FeedAll(SpeechVad vad, IEnumerable<byte[]> frames)
        {
            bool last = false;
            foreach (var f in frames) last = Feed(vad, f);
            return last;
        }

        // ---------- 会判成语音的 ----------

        [Fact]
        public void 类语音_判为语音()
        {
            var vad = new SpeechVad();
            Assert.True(FeedAll(vad, SpeechLike(8000, 40)), "有音节起伏的类语音应当被判为语音");
        }

        [Fact]
        public void 低电平类语音_仍判为语音()
        {
            // 直接回归：实测那段真人录音的语音 RMS 只有 469
            var vad = new SpeechVad();
            Assert.True(FeedAll(vad, SpeechLike(400, 40)), "amp 400 的语音应当仍被判为语音");
        }

        [Fact]
        public void 噪声之上的类语音_仍判为语音()
        {
            var vad = new SpeechVad();
            FeedAll(vad, Noise(300, 60));                 // 先让噪声底学会
            Assert.True(vad.IsConverged);

            // 噪声 + 语音（真实场景的样子）：逐样本相加
            var noise = new List<byte[]>(Noise(300, 40, 999u));
            var speech = new List<byte[]>(SpeechLike(3000, 40));
            for (int i = 0; i < speech.Count; i++)
            {
                for (int k = 0; k < FrameBytes / 2; k++)
                {
                    short n = (short)(noise[i][k * 2] | (noise[i][k * 2 + 1] << 8));
                    short s = (short)(speech[i][k * 2] | (speech[i][k * 2 + 1] << 8));
                    int v = Math.Clamp(n + s, -32768, 32767);
                    speech[i][k * 2] = (byte)(v & 0xFF);
                    speech[i][k * 2 + 1] = (byte)((v >> 8) & 0xFF);
                }
            }
            Assert.True(FeedAll(vad, speech), "噪声之上的语音应当被判出来");
        }

        // ---------- 会判成非语音的 ----------

        [Fact]
        public void 纯静音_判为非语音()
        {
            var vad = new SpeechVad();
            Assert.False(FeedAll(vad, Silence(10)));
        }

        [Fact]
        public void 稳态纯音_判为非语音_这是正确行为()
        {
            // 稳态 = 背景。频谱信噪比判据下纯音被学成噪声底，之后它就不再"高于背景"了。
            // 真实语音靠音节起伏才判得出来——这条测试把这个语义钉死，免得后人以为它是 bug。
            var vad = new SpeechVad();
            Assert.False(FeedAll(vad, Enumerable.Range(0, 60).Select(f => ToneFrame(8000, f * 480))));
        }

        [Fact]
        public void 稳态噪声_收敛后判为非语音()
        {
            var vad = new SpeechVad();
            FeedAll(vad, Noise(300, 80));
            Assert.True(vad.IsConverged);
            Assert.False(FeedAll(vad, Noise(300, 10, 777u)), "噪声底学会后，同类噪声不该再判成语音");
        }

        // ---------- 收敛（安全阀） ----------

        [Fact]
        public void 从未见过背景_不收敛()
        {
            // 一开场就连续说话时 VAD 无权接管，分段器应回落能量判据。
            // 构造：先一帧静音给噪声底定种（≈0），之后全是强信号——此后每帧都判语音，
            // 收敛计数不再增长，于是"它从没见过背景"这件事被如实反映出来。
            var vad = new SpeechVad();
            Feed(vad, new byte[FrameBytes]);
            FeedAll(vad, Enumerable.Range(0, 200).Select(f => ToneFrame(8000, f * 480)));

            Assert.False(vad.IsConverged, "只见过语音的 VAD 不该声称自己收敛");
        }

        [Fact]
        public void 静音若干帧后_收敛()
        {
            var vad = new SpeechVad();
            Assert.False(vad.IsConverged);
            FeedAll(vad, Silence(vad.ConvergenceFrames + 2));
            Assert.True(vad.IsConverged, "观察了足够多的非语音帧后应当收敛");
        }

        [Fact]
        public void 复位_清收敛但保留噪声底()
        {
            var vad = new SpeechVad();
            FeedAll(vad, Noise(300, 80));
            Assert.True(vad.IsConverged);
            var learned = vad.NoiseBands.ToArray();

            vad.Reset();

            Assert.False(vad.IsConverged);
            var after = vad.NoiseBands.ToArray();
            for (int b = 0; b < learned.Length; b++) Assert.Equal(learned[b], after[b], 6);
        }

        // ---------- 挂起与边界 ----------

        [Fact]
        public void 挂起_语音停止后保持若干帧()
        {
            var vad = new SpeechVad();
            FeedAll(vad, Noise(200, 40));                 // 先收敛
            Assert.True(vad.IsConverged);
            FeedAll(vad, SpeechLike(6000, 10));           // 说一句

            int held = 0;
            foreach (var f in Silence(60)) { if (Feed(vad, f)) held++; else break; }

            Assert.InRange(held, 1, vad.HangoverFrames + 1);
        }

        [Fact]
        public void 空帧与短帧_不崩()
        {
            var vad = new SpeechVad();
            Assert.False(vad.IsSpeech(new byte[2], 0, 2));
            Assert.False(vad.IsSpeech(Array.Empty<byte>(), 0, 0));
        }
    }
}
