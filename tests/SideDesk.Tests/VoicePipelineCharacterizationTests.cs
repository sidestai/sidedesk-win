using System;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 现状固化（characterization）：把两处**此前没有测试守着的既有行为**写死下来。
    ///
    /// 这不是"设计意图"，是"今天实际是什么"。固化它们的价值在于：
    /// 这两条行为以前是**隐形的** —— 谁改动了它们，没有任何测试会变红。
    /// 固化之后，任何改动都会立刻看到需要同步改什么、以及要说服谁。
    ///
    /// 两条都记在 ADR-0016 的"已固化现状"一节。
    /// </summary>
    public class VoicePipelineCharacterizationTests
    {
        private const int FrameBytes = VoiceSegmenter.FrameBytes;   // 960 = 30ms @16k/16bit/mono

        /// <summary>生产环境的真实块长：`WaveInEvent.BufferMilliseconds = 100`，流泵 `new byte[3200]`</summary>
        private const int ProductionBlockBytes = 3200;

        private static byte[] Noise(int bytes, int amp, uint seed)
        {
            var b = new byte[bytes];
            uint s = seed;
            for (int i = 0; i < bytes / 2; i++)
            {
                s = s * 1664525u + 1013904223u;
                int v = (int)(s >> 16) % (2 * amp + 1) - amp;
                b[i * 2] = (byte)(v & 0xFF);
                b[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }
            return b;
        }

        /// <summary>让降噪先学一段噪声底，这样它对这个电平的输入才会真的动手（否则透明放行）</summary>
        private static SpeechNoiseSuppressor Learned(int amp = 300, int frames = 60)
        {
            var ns = new SpeechNoiseSuppressor();
            for (int f = 0; f < frames; f++)
            {
                var n = Noise(FrameBytes, amp, (uint)(1000 + f));
                ns.Process(n, 0, n.Length, wasSpeech: false);
            }
            return ns;
        }

        // ---------- 现状一：降噪的有效覆盖率 ----------

        /// <summary>
        /// 测试里的喂入粒度是 **30ms 帧**（960 字节），此时整帧都被处理 —— 这是全部
        /// 11 条 <see cref="SpeechNoiseSuppressorTests"/> 所看到的形态。
        /// </summary>
        [Fact]
        public void 三十毫秒帧_整帧都被降噪()
        {
            var ns = Learned();
            var frame = Noise(FrameBytes, 400, 7);
            var original = (byte[])frame.Clone();

            ns.Process(frame, 0, frame.Length, wasSpeech: false);

            Assert.NotEqual(original, frame);   // 在学过的噪声底上，它确实动了手
        }

        /// <summary>
        /// **但生产环境的喂入粒度是 100ms 块**（3200 字节）。
        /// <para>
        /// `SpectralBands.Forward` 取的是 `Math.Min(SampleCount, count / 2)`，
        /// 而 `SampleCount` 恒为 480（30ms）；`InverseApply` 同样只写回前 480 个样本。
        /// 于是 **100ms 块里只有前 30ms 被降噪，后 70ms 逐字节透传** ——
        /// 有效覆盖率约 **30%**。
        /// </para>
        /// <para>
        /// 这条以前没有任何测试守着。固化它**不是认可它**：是在把"隐形的行为"
        /// 变成"显式的、有据可查的行为"。将来要修成全帧，就必须先改这条测试，
        /// 而那一刻正是应当被看见的。
        /// </para>
        /// </summary>
        [Fact]
        public void 百毫秒块_只有前三十毫秒被降噪_其余逐字节透传()
        {
            var ns = Learned();
            var block = Noise(ProductionBlockBytes, 400, 7);
            var original = (byte[])block.Clone();

            ns.Process(block, 0, block.Length, wasSpeech: false);

            // 前 30ms：被处理（在学过的噪声底上确实有增益变化）
            var head = new byte[FrameBytes];
            var headOrig = new byte[FrameBytes];
            Array.Copy(block, 0, head, 0, FrameBytes);
            Array.Copy(original, 0, headOrig, 0, FrameBytes);
            Assert.NotEqual(headOrig, head);

            // 后 70ms：**一个字节都不许动**
            for (int i = FrameBytes; i < ProductionBlockBytes; i++)
            {
                Assert.True(original[i] == block[i],
                    $"第 {i} 字节被改动了（应为透传区）：{original[i]} -> {block[i]}");
            }
        }

        // ---------- 现状二：VAD 的复位藏在分段器内部 ----------

        /// <summary>
        /// `VoiceSegmenter.Reset()` 内部会调 `_vad?.Reset()`（第 136 行），
        /// 而 `SpeechVad.Reset()` 只清**收敛计数 / 挂起 / 本帧判决**，**保留已学到的噪声底**。
        /// <para>
        /// 这条不变量此前**全库没有测试守着** —— 谁改掉 `VoiceSegmenter.Reset()` 里那一行，
        /// 不会有任何测试变红，症状只会在新会话里表现为"VAD 带着上个会话的收敛状态"。
        /// </para>
        /// <para>
        /// 注意调用方是**隐式**依赖它：`SenseVoiceRecognizer` / `WhisperVoiceRecognizer`
        /// 只调 `_segmenter.Reset()`，从不显式 `_vad.Reset()`。
        /// </para>
        /// </summary>
        [Fact]
        public void 分段器复位_VAD收敛状态被清_噪声底保留()
        {
            var vad = new SpeechVad();

            // 喂够静音帧让 VAD 收敛（并学到噪声底）
            for (int f = 0; f < 20; f++)
            {
                var quiet = Noise(FrameBytes, 60, (uint)(500 + f));
                vad.IsSpeech(quiet, 0, quiet.Length);
            }

            Assert.True(vad.IsConverged, "前置条件：喂了足够静音帧后 VAD 应当收敛");
            var noiseBefore = vad.NoiseBands.ToArray();

            // 只通过分段器复位 —— 这正是引擎的调用姿势
            var seg = new VoiceSegmenter(vad);
            seg.Reset();

            Assert.False(vad.IsConverged, "分段器复位必须把 VAD 的收敛状态清掉");

            // 噪声底保留（"保留已学电平"是既有语义，不是 bug）
            var noiseAfter = vad.NoiseBands.ToArray();
            Assert.Equal(noiseBefore.Length, noiseAfter.Length);
            for (int i = 0; i < noiseBefore.Length; i++)
            {
                Assert.True(Math.Abs(noiseBefore[i] - noiseAfter[i]) < 1e-9,
                    $"噪声底第 {i} 带被复位改动：{noiseBefore[i]} -> {noiseAfter[i]}");
            }
        }
    }
}
