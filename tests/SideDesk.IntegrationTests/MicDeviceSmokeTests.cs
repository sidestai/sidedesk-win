using System;
using System.Threading;
using NAudio.Wave;
using SideDesk.Services.Voice;
using Xunit;
using Xunit.Abstractions;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// **真实录音设备的第一跳**：`MicAudioSource` 向设备请求 16kHz/16bit/mono
    /// （`new WaveFormat(16000, 16, 1)`，由 WinMM/驱动负责转换），这条路能不能走通。
    ///
    /// <para><b>为什么单独测它</b>：`WaveInEvent` 打开设备并非总能成功 —— 有的设备或系统 APO
    /// 拒绝 16k 单声道，于是 <c>StartMic</c> 抛 <c>InvalidOperationException("麦克风启动失败")</c>，
    /// **整个语音功能当场不可用**。而这台机器上（或某台用户机器上）成不成立，
    /// 只有跑一次才知道：单测喂的是合成缓冲，端到端验证走的是 TTS 合出来的**流**
    /// （`StreamAudioSource`），谁都碰不到真实驱动。</para>
    ///
    /// <para><b>只验"开得开、格式谈得拢、回调来得了"，不验识别质量</b> ——
    /// 内容取决于现场有没有人说话，机器无从置喙；环境安静时 RMS 接近 0 是**正常**的，
    /// 所以这里不断言电平。</para>
    ///
    /// <para>无声卡的环境（CI）自行跳过：这条检查的价值本来就在**本机**，
    /// 换个环境跑不出结论。</para>
    /// </summary>
    [Trait("Category", "Integration")]
    public class MicDeviceSmokeTests
    {
        private readonly ITestOutputHelper _out;
        public MicDeviceSmokeTests(ITestOutputHelper output) => _out = output;

        [Fact]
        public void 默认录音设备_能按规范格式打开并送来数据()
        {
            if (WaveIn.DeviceCount == 0) { _out.WriteLine("SKIP: 无声卡设备"); return; }

            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                try { _out.WriteLine($"[{i}] {WaveIn.GetCapabilities(i).ProductName}"); }
                catch (Exception ex) { _out.WriteLine($"[{i}] <{ex.Message}>"); }
            }

            using var w = new WaveInEvent
            {
                // 与 MicAudioSource 逐字相同的格式请求 —— 这条测试要盯的就是它谈不谈得拢
                WaveFormat = new WaveFormat(VoiceFormat.SampleRate, VoiceFormat.BytesPerSample * 8, VoiceFormat.Channels),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4,
            };
            int blocks = 0;
            using var got = new ManualResetEventSlim(false);
            w.DataAvailable += (_, _) => { if (Interlocked.Increment(ref blocks) >= 3) got.Set(); };

            // 打开失败在这里就是真失败：生产路径上它会让 StartMic 抛出、语音功能整体不可用
            w.StartRecording();
            bool arrived = got.Wait(5000);
            w.StopRecording();

            Assert.True(arrived, $"5 秒内只收到 {blocks} 块（应 ≥3）——设备打开成功但回调没来");
            _out.WriteLine($"收到 {blocks} 块，格式协商通过");
        }
    }
}
