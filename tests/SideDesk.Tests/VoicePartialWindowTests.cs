using System.Collections.Generic;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>滑动窗口（ADR-0014）：节拍触发 / 边界清空 / 自适应降频 / 窗口上限</summary>
    public class VoicePartialWindowTests
    {
        private const int Frame = VoiceSegmenter.FrameBytes;

        private static byte[] Frames(int n) => new byte[n * Frame];

        private static (VoicePartialWindow win, List<(byte[] Pcm, int Rev)> got) Build(int intervalMs = 300)
        {
            var w = new VoicePartialWindow(decodeIntervalMs: intervalMs, hotZoneMs: 1500, maxWindowMs: 8000);
            var got = new List<(byte[], int)>();
            w.DecodeRequested += (pcm, rev) => got.Add((pcm, rev));
            return (w, got);
        }

        [Fact]
        public void 按节拍触发_且revision单调()
        {
            var (w, got) = Build(intervalMs: 300);   // 300ms / 30ms = 10 帧一次
            w.OnSpeechStart();
            for (int i = 0; i < 35; i++) w.Feed(Frames(1), Frame);

            Assert.Equal(3, got.Count);              // 10、20、30 帧各触发一次
            Assert.Equal(1, got[0].Rev);
            Assert.Equal(2, got[1].Rev);
            Assert.Equal(3, got[2].Rev);
        }

        [Fact]
        public void 快照长度递增_且是累积窗口()
        {
            var (w, got) = Build(intervalMs: 300);
            w.OnSpeechStart();
            for (int i = 0; i < 30; i++) w.Feed(Frames(1), Frame);

            Assert.Equal(3, got.Count);
            Assert.Equal(10 * Frame, got[0].Pcm.Length);
            Assert.Equal(20 * Frame, got[1].Pcm.Length);
            Assert.Equal(30 * Frame, got[2].Pcm.Length);
        }

        [Fact]
        public void 临时边界_清空窗口_下一快照不含边界前音频()
        {
            var (w, got) = Build(intervalMs: 300);
            w.OnSpeechStart();
            for (int i = 0; i < 20; i++) w.Feed(Frames(1), Frame);
            Assert.Equal(2, got.Count);

            w.OnBoundary();                          // 边界前音频已定稿

            for (int i = 0; i < 10; i++) w.Feed(Frames(1), Frame);
            Assert.Equal(3, got.Count);
            Assert.Equal(10 * Frame, got[2].Pcm.Length);  // 只含边界之后的 10 帧
        }

        [Fact]
        public void 自适应降频_解码慢则放大节拍_快则收回()
        {
            var (w, _) = Build(intervalMs: 400);
            int baseInterval = w.IntervalMs;

            w.ReportDecodeCost(2000);                 // 远超节拍 1.5 倍
            Assert.True(w.IntervalMs > baseInterval, "解码慢时应放大节拍");
            int grown = w.IntervalMs;

            w.ReportDecodeCost(10);                   // 远低于一半
            Assert.True(w.IntervalMs < grown, "解码恢复后应收回节拍");
        }

        [Fact]
        public void 降频有上限_不会无限放大()
        {
            var (w, _) = Build(intervalMs: 200);
            for (int i = 0; i < 20; i++) w.ReportDecodeCost(10_000);
            Assert.True(w.IntervalMs <= 200 * 4, "节拍上限为基础值的 4 倍");
        }

        [Fact]
        public void 窗口超上限_重新起算()
        {
            var w = new VoicePartialWindow(decodeIntervalMs: 200, hotZoneMs: 1500, maxWindowMs: 300);
            var got = new List<byte[]>();
            w.DecodeRequested += (pcm, _) => got.Add(pcm);
            w.OnSpeechStart();
            for (int i = 0; i < 40; i++) w.Feed(Frames(1), Frame);   // 1200ms，多次越过 300ms 上限

            Assert.NotEmpty(got);
            // 清空后重新起算 → 最后一个快照必然短于"从未清空"的累积长度
            Assert.True(got[^1].Length < 40 * Frame);
        }

        [Fact]
        public void 会话重置_丢弃累积音频()
        {
            var (w, got) = Build(intervalMs: 300);
            w.OnSpeechStart();
            for (int i = 0; i < 20; i++) w.Feed(Frames(1), Frame);
            w.Reset();
            for (int i = 0; i < 10; i++) w.Feed(Frames(1), Frame);

            Assert.Equal(3, got.Count);
            Assert.Equal(10 * Frame, got[2].Pcm.Length);   // 重置后重新起算
        }
    }
}
