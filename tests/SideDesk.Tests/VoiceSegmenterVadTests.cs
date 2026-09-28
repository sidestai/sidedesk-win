using System;
using System.Collections.Generic;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// VAD 接进分段器之后的效果（ADR-0015）。
    ///
    /// <para>这组测试的写法是**对照**：同一段信号，分别喂给"纯能量分段器"与"带 VAD 的分段器"，
    /// 断言两者产出不同——并说清哪个才是对的。没有对照就只是"新代码能跑"，
    /// 证明不了它修好了什么。</para>
    ///
    /// <para>复现的是实测诊断出的那个失败：**麦克风电平偏低时，分段器写死的绝对能量下限
    /// （<c>AbsoluteFloor = 250</c>）落在语音电平内部**，稍轻的音节被当成静音，段边界切在词中间
    /// （现象：句尾掉字、句首重复）。VAD 改用逐带噪声底判"是否高于背景"，与绝对电平解耦。</para>
    /// </summary>
    public class VoiceSegmenterVadTests
    {
        private const int FrameBytes = VoiceSegmenter.FrameBytes;

        private static byte[] Frame(int amp, int phase)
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

        /// <summary>
        /// 构造"低电平语音里夹一段更轻的音节"的信号。
        /// 关键数字：强音节 amp 400（RMS≈283，勉强高过 250 的绝对下限），
        /// 轻音节 amp 60（RMS≈42，**低于** 250）——能量判据会把后者当成静音。
        /// </summary>
        private static byte[] BuildQuietSpeechWithSoftPassage(out int leadFrames)
        {
            leadFrames = 40;                       // 前导静音：给 VAD 观察背景的机会
            var frames = new List<byte[]>();
            for (int i = 0; i < leadFrames; i++) frames.Add(new byte[FrameBytes]);
            for (int i = 0; i < 30; i++) frames.Add(Frame(400, i * 480));   // 强音节
            for (int i = 0; i < 25; i++) frames.Add(Frame(60, i * 480));    // 750ms 轻音节
            for (int i = 0; i < 30; i++) frames.Add(Frame(400, i * 480));   // 强音节
            for (int i = 0; i < 30; i++) frames.Add(new byte[FrameBytes]);  // 收尾静音

            var all = new byte[frames.Count * FrameBytes];
            for (int i = 0; i < frames.Count; i++) Array.Copy(frames[i], 0, all, i * FrameBytes, FrameBytes);
            return all;
        }

        private static List<byte[]> Collect(VoiceSegmenter seg, byte[] pcm)
        {
            var got = new List<byte[]>();
            seg.SegmentReady += s => got.Add(s);
            seg.Feed(pcm, 0, pcm.Length);
            seg.Flush();
            return got;
        }

        private static int TotalFrames(List<byte[]> segs)
        {
            int n = 0;
            foreach (var s in segs) n += s.Length / FrameBytes;
            return n;
        }

        [Fact]
        public void 低电平语音里的轻音节_纯能量会误切_带VAD不切()
        {
            var pcm = BuildQuietSpeechWithSoftPassage(out _);

            var energy = Collect(new VoiceSegmenter(), pcm);
            var withVad = Collect(new VoiceSegmenter(new SpeechVad()), pcm);

            // 纯能量：轻音节那 750ms 低于 AbsoluteFloor，被判成静音 → 一段语音被劈成两段
            Assert.True(energy.Count >= 2,
                $"纯能量分段器本应在这里误切（实际 {energy.Count} 段）——若为 1 段，说明这个复现已经失效，需重挑参数");

            // 带 VAD：轻音节仍远高于（几乎为零的）逐带噪声底 → 判为语音 → 整句完整
            Assert.Single(withVad);
            Assert.True(TotalFrames(withVad) > TotalFrames(energy),
                $"带 VAD 的段应当覆盖更多音频（带 VAD {TotalFrames(withVad)} 帧 vs 纯能量 {TotalFrames(energy)} 帧）");
        }

        [Fact]
        public void 前导静音不足时_VAD不接管_行为与纯能量一致()
        {
            // 安全阀：VAD 没见过足够的背景就不该改判决。把前导静音砍到 3 帧（< convergenceFrames）
            var full = BuildQuietSpeechWithSoftPassage(out int lead);
            int keepFrom = (lead - 3) * FrameBytes;
            var pcm = new byte[full.Length - keepFrom];
            Array.Copy(full, keepFrom, pcm, 0, pcm.Length);

            var energy = Collect(new VoiceSegmenter(), pcm);
            var withVad = Collect(new VoiceSegmenter(new SpeechVad()), pcm);

            Assert.Equal(energy.Count, withVad.Count);
            Assert.Equal(TotalFrames(energy), TotalFrames(withVad));
        }

        [Fact]
        public void 稳态噪声_能量判据全程误判_带VAD能正确收尾()
        {
            // 另一类失败：噪声响到超过能量阈值，纯能量会认为"一直在说话"，
            // 段永远收不住（只能等 15s 上限强制切段）。VAD 学会噪声底后能正常判出静音。
            // RMS ≈ 4000/√3 ≈ 2310，明显高过初始阈值 1500 —— 必须够响，"骗到"纯能量判据才算复现
            const int noiseAmp = 4000;
            var rng = new Random(42);
            var frames = new List<byte[]>();
            for (int i = 0; i < 120; i++)
            {
                var b = new byte[FrameBytes];
                for (int k = 0; k < FrameBytes / 2; k++)
                {
                    short v = (short)rng.Next(-noiseAmp, noiseAmp);
                    b[k * 2] = (byte)(v & 0xFF);
                    b[k * 2 + 1] = (byte)((v >> 8) & 0xFF);
                }
                frames.Add(b);
            }
            var pcm = new byte[frames.Count * FrameBytes];
            for (int i = 0; i < frames.Count; i++) Array.Copy(frames[i], 0, pcm, i * FrameBytes, FrameBytes);

            var energy = Collect(new VoiceSegmenter(), pcm);
            var withVad = Collect(new VoiceSegmenter(new SpeechVad()), pcm);

            // 纯能量：噪声被当成语音，产出的是"一整段很长的语音"（受 15s 上限约束）
            Assert.True(energy.Count >= 1, "纯能量应当把噪声误判成语音");
            // 带 VAD：噪声底学会之后判为非语音 → 不产出这种长段
            Assert.True(TotalFrames(withVad) < TotalFrames(energy),
                $"带 VAD 应显著减少把噪声当语音的量（带 VAD {TotalFrames(withVad)} 帧 vs 纯能量 {TotalFrames(energy)} 帧）");
        }
    }
}
