using System;
using System.IO;
using System.Threading;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 前端管线（ADR-0016）。测的是**它自己的不变量** —— 采集行为本身由既有六组护栏测试守着
    /// （它们一字未改即为回归证明）。
    /// </summary>
    public class VoiceFrontEndTests
    {
        private const int FrameBytes = VoiceSegmenter.FrameBytes;

        private static byte[] Tone(int amp = 6000, int frameIndex = 0)
        {
            var b = new byte[FrameBytes];
            for (int i = 0; i < FrameBytes / 2; i++)
            {
                short s = (short)(amp * Math.Sin(2 * Math.PI * 440 * (i + frameIndex * 480) / 16000.0));
                b[i * 2] = (byte)(s & 0xFF);
                b[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            return b;
        }

        private static byte[] Quiet(int frameIndex)
        {
            var b = new byte[FrameBytes];
            uint s = (uint)(500 + frameIndex);
            for (int i = 0; i < FrameBytes / 2; i++)
            {
                s = s * 1664525u + 1013904223u;
                int v = (int)(s >> 16) % 121 - 60;      // 低电平噪声
                b[i * 2] = (byte)(v & 0xFF);
                b[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }
            return b;
        }

        // ---------- 不变量一：Reset 之后 VAD 不再处于收敛态 ----------

        /// <summary>
        /// <see cref="VoiceFrontEnd.Reset"/> 之后 VAD 必须**不再收敛**（新会话要重新观察背景才有权接管判决），
        /// 而**已学到的噪声底要保留**（那是"这个房间有多吵"的知识，不该扔）。
        /// <para>
        /// **这条测试守的是不变量，不是那处冗余调用。** <see cref="VoiceFrontEnd.Reset"/> 里
        /// 显式再调一次 <c>_vad?.Reset()</c> 是**有意冗余**（分段器内部同样会调）——
        /// 删掉它行为完全一样，这条测试**不会变红**。它的价值在于：哪天
        /// <c>VoiceSegmenter.Reset()</c> 不再清 VAD（或清了别的东西），这条会立刻发现。
        /// </para>
        /// </summary>
        [Fact]
        public void 复位_清掉VAD收敛态_但保留已学噪声底()
        {
            var fe = new VoiceFrontEnd("Test", new SpeechVad());
            Assert.NotNull(fe.Vad);

            for (int f = 0; f < 20; f++)
            {
                var q = Quiet(f);
                fe.Vad!.IsSpeech(q, 0, q.Length);
            }
            Assert.True(fe.Vad!.IsConverged, "前置条件：喂够静音帧后 VAD 应当收敛");
            var noiseBefore = fe.Vad.NoiseBands.ToArray();

            fe.Reset();

            Assert.False(fe.Vad.IsConverged, "复位必须清掉收敛状态");
            var noiseAfter = fe.Vad.NoiseBands.ToArray();
            Assert.Equal(noiseBefore.Length, noiseAfter.Length);
            for (int i = 0; i < noiseBefore.Length; i++)
                Assert.True(Math.Abs(noiseBefore[i] - noiseAfter[i]) < 1e-9,
                    $"噪声底第 {i} 带被复位改动：{noiseBefore[i]} -> {noiseAfter[i]}");
        }

        /// <summary>无 VAD 构造（老路径）时 <see cref="VoiceFrontEnd.Reset"/> 不得抛</summary>
        [Fact]
        public void 无VAD_复位不抛()
        {
            var fe = new VoiceFrontEnd("Test", vad: null);
            Assert.Null(fe.Vad);
            fe.Reset();   // 不抛即通过
            fe.Dispose();
        }

        // ---------- 不变量二：停止采集时冲刷在途段 ----------

        /// <summary>
        /// <see cref="VoiceFrontEnd.StopCapturing"/> 必须**冲刷**在途语音段（最后一句不丢），
        /// 且要在流泵排空**之后**做 —— 顺序反了会丢掉尾部音频。
        /// 这里用一次性喂完的流验证"松手后尾段仍产出"。
        /// </summary>
        [Fact]
        public void 停止采集_冲刷在途段()
        {
            var fe = new VoiceFrontEnd("Test");
            int segments = 0;
            fe.Segmenter.SegmentReady += _ => Interlocked.Increment(ref segments);

            // 400ms 语音 + 100ms 静音：够形成一段（下界 300ms），但不足以触发 600ms 句尾
            var ms = new MemoryStream();
            for (int f = 0; f < 12; f++) { var t = Tone(6000, f); ms.Write(t, 0, t.Length); }
            for (int f = 0; f < 3; f++) { var z = new byte[FrameBytes]; ms.Write(z, 0, z.Length); }
            ms.Position = 0;

            fe.StartStream(ms);
            Thread.Sleep(200);          // 让泵把音频读完
            fe.StopCapturing();

            Assert.True(segments >= 1, $"松手后应冲刷出至少一段，实际 {segments}");
            fe.Dispose();
        }

        /// <summary>
        /// <see cref="VoiceFrontEnd.Dispose"/> **不**冲刷 —— 释放路径上冲刷会触发
        /// <c>SegmentReady</c>，而调用方（异常/切引擎）并没有等着收文本，那是一次行为变化。
        /// </summary>
        [Fact]
        public void 释放_不冲刷()
        {
            var fe = new VoiceFrontEnd("Test");
            int segments = 0;
            fe.Segmenter.SegmentReady += _ => Interlocked.Increment(ref segments);

            var ms = new MemoryStream();
            for (int f = 0; f < 12; f++) { var t = Tone(6000, f); ms.Write(t, 0, t.Length); }
            ms.Position = 0;

            fe.StartStream(ms);
            Thread.Sleep(200);
            fe.Dispose();

            Assert.Equal(0, segments);
        }
    }
}
