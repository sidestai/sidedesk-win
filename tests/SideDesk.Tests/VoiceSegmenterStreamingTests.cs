using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 分段器的流式扩展（ADR-0014）：临时边界 / 逐帧上抛 / 语音起点。
    /// 与 VoiceSegmenterTests（既有语义的回归保护）分开成文件——那边一字未改。
    /// </summary>
    public class VoiceSegmenterStreamingTests
    {
        private const int Frame = VoiceSegmenter.FrameBytes; // 960B = 30ms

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

        private sealed class Tap
        {
            public readonly List<byte[]> Segments = new();
            public readonly List<byte[]> Provisionals = new();
            public readonly List<byte[]> Frames = new();
            public int SpeechStartedCount;
        }

        private static Tap Attach(VoiceSegmenter seg)
        {
            var t = new Tap();
            seg.SegmentReady += b => t.Segments.Add(b);
            seg.ProvisionalSegmentReady += b => t.Provisionals.Add(b);
            seg.SpeechFrame += b => t.Frames.Add(b);
            seg.SpeechStarted += () => t.SpeechStartedCount++;
            return t;
        }

        [Fact]
        public void 语音起点_仅触发一次()
        {
            var seg = new VoiceSegmenter();
            var tap = Attach(seg);
            seg.Feed(Speech(40), 0, 40 * Frame);
            seg.Feed(Silence(25), 0, 25 * Frame);
            seg.Feed(Speech(40), 0, 40 * Frame);   // 第二段语音
            seg.Feed(Silence(25), 0, 25 * Frame);
            Assert.Equal(2, tap.SpeechStartedCount); // 每段一次，不随帧重复
        }

        [Fact]
        public void 纯静音_无语音起点无临时边界()
        {
            var seg = new VoiceSegmenter();
            var tap = Attach(seg);
            seg.Feed(Silence(200), 0, 200 * Frame);
            Assert.Equal(0, tap.SpeechStartedCount);
            Assert.Empty(tap.Provisionals);
            Assert.Empty(tap.Segments);
        }

        [Fact]
        public void 段内短静音_产出临时边界_且整段语义不变()
        {
            var seg = new VoiceSegmenter();
            var tap = Attach(seg);
            // 2 秒语音（60 帧 ≥ 临时边界要求的 1.5s）后接 240ms 静音 → 触发一次临时边界
            seg.Feed(Speech(60), 0, 60 * Frame);
            seg.Feed(Silence(8), 0, 8 * Frame);

            Assert.Single(tap.Provisionals);

            // 静音继续到 600ms → 句尾，整段照常产出（既有语义未变）
            seg.Feed(Silence(12), 0, 12 * Frame);
            Assert.Single(tap.Segments);
        }

        [Fact]
        public void 临时边界是整段的前缀_且更短()
        {
            var seg = new VoiceSegmenter();
            var tap = Attach(seg);
            seg.Feed(Speech(60), 0, 60 * Frame);
            seg.Feed(Silence(8), 0, 8 * Frame);
            seg.Feed(Silence(12), 0, 12 * Frame);

            var whole = Assert.Single(tap.Segments);
            var partial = Assert.Single(tap.Provisionals);
            Assert.True(partial.Length <= whole.Length, "临时边界不应超过整段");
            // 逐字节是前缀：临时块就是"整段的前 N 帧"
            Assert.True(partial.SequenceEqual(whole.Take(partial.Length)),
                "临时边界必须是整段的前缀（同一批帧，只是截断）");
        }

        [Fact]
        public void 逐帧上抛_帧数与语音帧一致且每个都是独立数组()
        {
            var seg = new VoiceSegmenter();
            var tap = Attach(seg);
            seg.Feed(Speech(30), 0, 30 * Frame);

            Assert.Equal(30, tap.Frames.Count);
            Assert.All(tap.Frames, f => Assert.Equal(Frame, f.Length));
            // 别名陷阱回归：每一帧必须是独立数组（不能被内部 _carry 复用覆写）
            var first = tap.Frames[0];
            Assert.False(ReferenceEquals(first, tap.Frames[1]));
        }

        [Fact]
        public void 临时边界不触发_语音段不足最小时长()
        {
            var seg = new VoiceSegmenter();
            var tap = Attach(seg);
            // 1.2 秒语音（40 帧 < 50）后接 240ms 静音：不满足 ProvisionalMinFrames，不应有临时边界
            seg.Feed(Speech(40), 0, 40 * Frame);
            seg.Feed(Silence(8), 0, 8 * Frame);
            Assert.Empty(tap.Provisionals);
        }
    }
}
