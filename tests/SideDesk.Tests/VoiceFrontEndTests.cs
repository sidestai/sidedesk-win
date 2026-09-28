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

        // ---------- 不变量六：Start 之后立刻 Stop 不得丢光音频 ----------

        /// <summary>
        /// **回归守卫**：<c>StartStream(有限流)</c> 之后**立刻** <c>StopCapturing()</c>，
        /// 泵必须仍把流读完 —— 不能因为"还没开始读就被通知停"而一个字节都不读。
        /// <para>
        /// 坏过的样子：<c>StopCapturing</c> 先调 <c>src.Stop()</c>（把 <c>_pumping</c> 置 false）
        /// 再 Join。泵线程若尚未跑到 <c>while (_pumping)</c> 那一行，就等于**从未读过任何数据**，
        /// 整段音频凭空消失 —— 比"丢尾部"严重得多。
        /// 症状离现场很远：集成测试里表现为"12 秒音频、会话墙钟 0.00 秒"。
        /// </para>
        /// <para>
        /// 上面那条 <c>停止采集_冲刷在途段</c> 靠 <c>Sleep(200)</c> 让泵先跑起来，
        /// **恰好掩盖了它** —— 那 200ms 就是这里去掉的东西。
        /// </para>
        /// </summary>
        [Fact]
        public void 立刻停止_泵仍须把流读完()
        {
            var fe = new VoiceFrontEnd("Test");
            int segments = 0;
            fe.Segmenter.SegmentReady += _ => Interlocked.Increment(ref segments);

            var ms = new MemoryStream();
            for (int f = 0; f < 12; f++) { var t = Tone(6000, f); ms.Write(t, 0, t.Length); }
            for (int f = 0; f < 3; f++) { var z = new byte[FrameBytes]; ms.Write(z, 0, z.Length); }
            ms.Position = 0;

            fe.StartStream(ms);
            fe.StopCapturing();          // ← 不 Sleep：这条测的就是"来不及读"的那个窗口

            Assert.True(segments >= 1,
                $"立刻停止后一段都没产出（{segments}）——泵在开始读之前就被切断了，整段音频丢失");
            fe.Dispose();
        }

        // ---------- 不变量五：泵线程句柄必须在构造期就可用 ----------

        /// <summary>
        /// **回归守卫**：<see cref="VoiceFrontEnd.StopCapturing"/> 必须**等流泵把它手里那一块喂完**
        /// 再冲刷分段器。
        /// <para>
        /// 曾经坏过：泵线程在 <c>StreamAudioSource.Start</c> 里才创建、句柄也在那里才赋值，
        /// 而调用方在 <c>Start</c> **之前**就读了它 ⇒ 永远是 null ⇒ <c>Join</c> 整段被跳过。
        /// 后果正是注释里警告过的"丢尾部音频"：松手时泵正卡在 <c>Read</c> 上的那一块，
        /// 会晚于 <c>Flush</c> 到达分段器。当时没有测试守这一条（既有那两条都靠
        /// <c>Sleep(200)</c> 让泵先跑完，恰好掩盖了这个缺陷）。
        /// </para>
        /// <para>
        /// 构造：第一块立刻给出，第二块**卡在闸门上**。Join 生效 ⇒ <c>StopCapturing</c>
        /// 一直不返回，直到放行；句柄再丢 ⇒ 它立刻返回。
        /// </para>
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task 停止采集_必须等流泵把在途块喂完()
        {
            var fe = new VoiceFrontEnd("Test");
            var stream = new GatedStream();

            fe.StartStream(stream);
            Assert.True(stream.WaitSecondReadEntered(3000), "前置条件：泵应当已进入第二次 Read");

            var stop = System.Threading.Tasks.Task.Run(() => fe.StopCapturing());

            var first = await System.Threading.Tasks.Task
                .WhenAny(stop, System.Threading.Tasks.Task.Delay(400));
            Assert.True(first != stop,
                "StopCapturing 在泵还卡在 Read 时就返回了 —— 泵线程句柄没被跟踪，Join 被跳过（尾部音频会丢）");

            stream.ReleaseGate();
            await stop;   // 放行后应当正常完成；内部抛异常则测试失败

            fe.Dispose();
        }

        /// <summary>第一次 Read 立刻给一块 100ms 音频，第二次 Read 卡住直到放行</summary>
        private sealed class GatedStream : Stream
        {
            private readonly ManualResetEventSlim _entered = new(false);
            private readonly ManualResetEventSlim _gate = new(false);
            private int _reads;

            public bool WaitSecondReadEntered(int ms) => _entered.Wait(ms);
            public void ReleaseGate() => _gate.Set();

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (Interlocked.Increment(ref _reads) == 1)
                {
                    var t = Tone(6000);
                    for (int i = 0; i < count; i++) buffer[offset + i] = t[i % t.Length];
                    return count;
                }
                _entered.Set();
                _gate.Wait(10000);
                return 0;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
