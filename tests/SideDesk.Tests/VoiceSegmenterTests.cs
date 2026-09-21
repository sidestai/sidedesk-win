using System;
using System.Collections.Generic;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>能量分段器（issue #44）：语音段边界/pre-roll/静音丢弃/强制切段/冲刷——合成 PCM 穷举</summary>
    public class VoiceSegmenterTests
    {
        private const int Frame = VoiceSegmenter.FrameBytes; // 960B = 30ms

        /// <summary>生成指定帧数的正弦语音帧（振幅远高于阈值）与静音帧</summary>
        private static byte[] Speech(int frames) => Tone(frames, amp: 8000);
        private static byte[] Silence(int frames) => Tone(frames, amp: 0);

        private static byte[] Tone(int frames, int amp)
        {
            var buf = new byte[frames * Frame];
            for (int f = 0; f < frames; f++)
                for (int i = 0; i < Frame / 2; i++)
                {
                    short s = (short)(amp * Math.Sin(2 * Math.PI * 440 * i / 16000.0));
                    buf[f * Frame + i * 2] = (byte)(s & 0xFF);
                    buf[f * Frame + i * 2 + 1] = (byte)(s >> 8);
                }
            return buf;
        }

        private static List<byte[]> Collect(Action<VoiceSegmenter> act)
        {
            var seg = new VoiceSegmenter();
            var got = new List<byte[]>();
            seg.SegmentReady += b => got.Add(b);
            act(seg);
            return got;
        }

        [Fact]
        public void 语音_静音_产出单段()
        {
            var got = Collect(s =>
            {
                s.Feed(Speech(30), 0, 30 * Frame);   // 900ms 语音
                s.Feed(Silence(25), 0, 25 * Frame);  // 750ms 静音 → 句尾
            });
            Assert.Single(got);
            // pre-roll 回溯 7 帧 + 语音 30 帧 = 37 帧（静音帧不并入）
            Assert.InRange(got[0].Length, 30 * Frame, 40 * Frame);
        }

        [Fact]
        public void 短促噪声_丢弃()
        {
            var got = Collect(s =>
            {
                s.Feed(Speech(3), 0, 3 * Frame);     // 90ms——连语音起点都没凑齐
                s.Feed(Silence(30), 0, 30 * Frame);
            });
            Assert.Empty(got);
        }

        [Fact]
        public void 两段语音_间以静音_产出两段()
        {
            var got = Collect(s =>
            {
                s.Feed(Speech(20), 0, 20 * Frame);
                s.Feed(Silence(25), 0, 25 * Frame);
                s.Feed(Speech(20), 0, 20 * Frame);
                s.Feed(Silence(25), 0, 25 * Frame);
            });
            Assert.Equal(2, got.Count);
        }

        [Fact]
        public void 连续语音超上限_强制切段不丢内容()
        {
            var got = Collect(s => s.Feed(Speech(600), 0, 600 * Frame)); // 18s 连续 → 15s 强制切 + 剩段待冲刷
            Assert.True(got.Count >= 1);
            s_final_check(got, 1);
        }

        private static void s_final_check(List<byte[]> got, int minCount)
        {
            // 首段应为上限（500 帧 = 15s，加 pre-roll 略多）
            Assert.InRange(got[0].Length, 500 * Frame, 515 * Frame);
            Assert.True(got.Count >= minCount);
        }

        [Fact]
        public void 冲刷_在途段产出且短段丢弃()
        {
            var l1 = new List<byte[]>();
            var s1 = new VoiceSegmenter();
            s1.SegmentReady += b => l1.Add(b);
            s1.Feed(Speech(20), 0, 20 * Frame);
            Assert.True(s1.Flush());        // 在途 600ms ≥ 最短 300ms → 产出
            Assert.Single(l1);

            var l2 = new List<byte[]>();
            var s2 = new VoiceSegmenter();
            s2.SegmentReady += b => l2.Add(b);
            s2.Feed(Speech(5), 0, 5 * Frame); // 尚未凑齐起点(4帧后进入语音,1帧在途) → 冲刷丢弃
            s2.Flush();
            Assert.Empty(l2);
        }

        [Fact]
        public void 任意块长切分_等价整块()
        {
            var whole = Collect(s => { s.Feed(Speech(30), 0, 30 * Frame); s.Feed(Silence(25), 0, 25 * Frame); });
            var chunked = Collect(s =>
            {
                var all = new List<byte>();
                all.AddRange(Speech(30)); all.AddRange(Silence(25));
                var buf = all.ToArray();
                for (int off = 0; off < buf.Length; off += 137) // 非帧整数倍切分
                    s.Feed(buf, off, Math.Min(137, buf.Length - off));
            });
            Assert.Equal(whole.Count, chunked.Count);
            Assert.Equal(whole[0].Length, chunked[0].Length); // 帧对齐后结果一致
        }

        [Fact]
        public void 静音输入_零产出()
        {
            var got = Collect(s => s.Feed(Silence(200), 0, 200 * Frame));
            Assert.Empty(got);
        }

        [Fact]
        public void RMS_计算正确()
        {
            var frame = new byte[VoiceSegmenter.FrameBytes];
            short v = 1000;
            for (int i = 0; i < frame.Length / 2; i++)
            { frame[i * 2] = (byte)(v & 0xFF); frame[i * 2 + 1] = (byte)(v >> 8); }
            Assert.Equal(1000.0, VoiceSegmenter.ComputeRms(frame), 1);
            Assert.Equal(0.0, VoiceSegmenter.ComputeRms(new byte[VoiceSegmenter.FrameBytes]), 1);
        }

        /// <summary>逐帧能量回调（#84 声波动画供源）：每帧一次、归一化到 [0,1]、语音帧显著高于静音帧</summary>
        [Fact]
        public void 帧能量回调_每帧一次且归一化()
        {
            var seg = new VoiceSegmenter();
            var levels = new List<double>();
            seg.FrameEnergy += levels.Add;

            seg.Feed(Speech(10), 0, 10 * Frame);
            seg.Feed(Silence(5), 0, 5 * Frame);

            Assert.Equal(15, levels.Count);                       // 每个完整帧一次（与是否在语音段无关）
            Assert.All(levels, v => Assert.InRange(v, 0.0, 1.0)); // 归一化
            Assert.True(levels[0] > 0.1, "语音帧能量应明显大于 0"); // 8000 振幅 / 32768 ≈ 0.17
            Assert.Equal(0.0, levels[^1]);                        // 静音帧为 0
        }
    }
}
