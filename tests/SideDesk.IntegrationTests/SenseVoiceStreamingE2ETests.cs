using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading.Tasks;
using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// SenseVoice 流式管线真机验证（ADR-0014）：TTS 生成中文语音 → 模拟手机扫码 PCM 流
    /// （16kHz/16bit/mono，即冻结协议格式）喂入 → 断言流式不变式。
    ///
    /// <para><b>本文件测的不是"识别准不准"，而是"流式改造有没有把文本搞乱"</b>——那是引擎层与
    /// 归并层拼装正确性的问题，与模型质量无关。模型措辞抖动不构成本测试的失败理由。</para>
    ///
    /// <para>需要模型预置（环境变量 <c>SIDESK_SENSEVOICE_MODEL_DIR</c> 指向含
    /// <c>model.int8.onnx</c> + <c>tokens.txt</c> 的目录），未设置/目录不存在时跳过（CI 无模型）。
    /// 本机准备模型见 <c>docs/build.md</c> 的「SenseVoice 语音模型预置」节。</para>
    /// </summary>
    [Trait("Category", "Integration")]
    public class SenseVoiceStreamingE2ETests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper _out;

        public SenseVoiceStreamingE2ETests(Xunit.Abstractions.ITestOutputHelper output) => _out = output;

        private static string? ModelDir => Environment.GetEnvironmentVariable("SIDESK_SENSEVOICE_MODEL_DIR");

        private static bool ModelAvailable =>
            ModelDir is { Length: > 0 } d
            && File.Exists(Path.Combine(d, "model.int8.onnx"))
            && File.Exists(Path.Combine(d, "tokens.txt"));

        /// <summary>TTS 生成 16k/16bit/mono wav → 去掉 44 字节头返回裸 PCM</summary>
        private static byte[] SynthPcm(string text, out string wavPath)
        {
            wavPath = Path.Combine(Path.GetTempPath(), $"sensevoice-e2e-{Guid.NewGuid():N}.wav");
            using (var synth = new SpeechSynthesizer())
            {
                synth.SetOutputToWaveFile(wavPath, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                synth.Speak(text);
            } // 释放后才可读文件（SAPI 写句柄在 Dispose 时关闭）
            return File.ReadAllBytes(wavPath)[44..];
        }

        /// <summary>
        /// 跑一轮完整会话，回收全部快照与整句。
        /// </summary>
        private static async Task<(List<VoiceTranscript> Snapshots, List<string> Sentences)> RunSessionAsync(string pcmText)
        {
            var pcm = SynthPcm(pcmText, out var wav);
            try
            {
                using var recognizer = new SenseVoiceRecognizer();
                var snapshots = new List<VoiceTranscript>();
                var sentences = new List<string>();
                var completed = new TaskCompletionSource();

                recognizer.TranscriptChanged += t => { lock (snapshots) snapshots.Add(t); };
                recognizer.SentenceRecognized += s => { lock (sentences) sentences.Add(s); };
                recognizer.Completed += () => completed.TrySetResult();

                Assert.True(recognizer.SupportsPartialResults, "SenseVoice 档必须声明支持流式中间结果");

                recognizer.StartStream(new MemoryStream(pcm));
                await recognizer.StopAsync();
                await Task.WhenAny(completed.Task, Task.Delay(20000));

                lock (snapshots) lock (sentences)
                    return (new List<VoiceTranscript>(snapshots), new List<string>(sentences));
            }
            finally { try { File.Delete(wav); } catch { } }
        }

        /// <summary>
        /// <b>终态一致性（本文件最重要的一条）</b>：会话结束时的快照全文，必须**逐字等于**
        /// 各整句 <see cref="IVoiceRecognizer.SentenceRecognized"/> 的拼接。
        ///
        /// <para>两条通道由同一份权威结果驱动（段末 <c>SealSegment</c> 与 <c>SentenceRecognized</c> 同源），
        /// 一旦不等就说明归并层漏了或重了——这正是"流式改造把文本搞乱"的典型故障，
        /// 且它在纯单测里看不出来（单测喂的是构造好的文本，不是真解码器的产物）。</para>
        /// </summary>
        [Fact]
        public async Task 终态一致性_快照全文等于整句拼接()
        {
            if (!ModelAvailable) return;

            var (snapshots, sentences) = await RunSessionAsync("今天天气不错，帮我把这句话转成文字。");
            Assert.NotEmpty(snapshots);

            var finalSnapshot = snapshots[^1];
            string joined = string.Concat(sentences);

            Assert.False(string.IsNullOrWhiteSpace(finalSnapshot.Text), "流式通道未产出任何文本");
            Assert.Equal(joined, finalSnapshot.Text);
        }

        /// <summary>快照的 revision 必须严格单调递增——消费端靠它丢弃慢到的旧结果。</summary>
        [Fact]
        public async Task 快照_revision单调递增()
        {
            if (!ModelAvailable) return;

            var (snapshots, _) = await RunSessionAsync("今天天气不错，帮我把这句话转成文字。");
            for (int i = 1; i < snapshots.Count; i++)
                Assert.True(snapshots[i].Revision > snapshots[i - 1].Revision,
                    $"第 {i} 个快照 revision 未递增：{snapshots[i - 1].Revision} → {snapshots[i].Revision}");
        }

        /// <summary>水位线只前进不后退——它之前的文本已被判定为不可修订，后退会让注入路径回改已定稿内容。</summary>
        [Fact]
        public async Task 快照_水位线单调不减()
        {
            if (!ModelAvailable) return;

            var (snapshots, _) = await RunSessionAsync("今天天气不错，帮我把这句话转成文字。");
            for (int i = 1; i < snapshots.Count; i++)
            {
                Assert.True(snapshots[i].CommittedLength >= snapshots[i - 1].CommittedLength,
                    $"第 {i} 个快照水位线后退：{snapshots[i - 1].CommittedLength} → {snapshots[i].CommittedLength}");
                Assert.InRange(snapshots[i].CommittedLength, 0, snapshots[i].Text.Length);
            }
        }

        /// <summary>
        /// 长度足够的中文语音应当产出**中间**快照（不只是段末那一次）——这是"边说边出字"的实证。
        ///
        /// <para>断言取宽松下界（≥2）：中间快照次数取决于 TTS 时长与节拍的相对关系，
        /// SAPI 合成语的时长在机器间有抖动，卡死具体次数会变成脆弱测试。
        /// 真正的强度由上面三条不变式承担。</para>
        /// </summary>
        [Fact]
        public async Task 长语音_产出中间快照()
        {
            if (!ModelAvailable) return;

            // 念长一点，确保越过多个滑动窗口节拍（tuning.json → voice.stream.decodeIntervalMs）
            var (snapshots, _) = await RunSessionAsync(
                "今天天气不错，我们下午三点开个会，讨论一下下个季度的计划，顺便把上次遗留的问题过一遍，你看方便吗。");

            Assert.True(snapshots.Count >= 2,
                $"只收到 {snapshots.Count} 个快照——未走流式路径（慢到的中间结果可能被整句覆盖，请查节拍与分段器的临时边界）");
        }

        /// <summary>纯静音不应产出任何文本，也不应抛异常（流式路径的空输入健壮性）。</summary>
        [Fact]
        public async Task 纯静音_无输出且不崩溃()
        {
            if (!ModelAvailable) return;

            using var recognizer = new SenseVoiceRecognizer();
            var snapshots = new List<VoiceTranscript>();
            recognizer.TranscriptChanged += t => { lock (snapshots) snapshots.Add(t); };

            recognizer.StartStream(new MemoryStream(new byte[32000]));   // 1s 静音
            await recognizer.StopAsync();

            Assert.All(snapshots, t => Assert.Equal("", t.Text));
        }

        /// <summary>
        /// <b>实时率（RTF）必须小于 1</b>——这是 ADR-0014 落地顺序里「步骤 0 测 RTF」的固化形式，
        /// 也是整个滑动窗口方案成立的**前提**：设计上每 400ms 就要把当前窗口重解一次，
        /// 解码慢于音频产生速度的话，队列只会恒久积压，出字越来越迟直到完全跟不上。
        ///
        /// <para>这里量的是"整场会话墙钟时间 / 音频时长"的**上界**（含分段、调度、线程切换开销，
        /// 不只是纯解码耗时），所以真实 RTF 只会更好。上界够用，就不必再去拆细。</para>
        ///
        /// <para>实测值通过 <see cref="Xunit.Abstractions.ITestOutputHelper"/> 打印——
        /// 换机器/换模型时先看这个数，再决定 <c>tuning.json</c> 的
        /// <c>voice.stream.decodeIntervalMs</c> 与 <c>hotZoneMs</c>。断言留了充足余量，
        /// 只在"方案不成立"这种量级的问题上才红。</para>
        /// </summary>
        [Fact]
        public async Task 实时率_解码快于实时()
        {
            if (!ModelAvailable) return;

            const string text = "今天天气不错，我们下午三点开个会，讨论一下下个季度的计划，顺便把上次遗留的问题过一遍，你看方便吗。";
            var pcm = SynthPcm(text, out var wav);
            try
            {
                double audioSeconds = pcm.Length / 2.0 / 16000.0;

                using var recognizer = new SenseVoiceRecognizer();
                var done = new TaskCompletionSource();
                recognizer.Completed += () => done.TrySetResult();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                recognizer.StartStream(new MemoryStream(pcm));
                await recognizer.StopAsync();
                await Task.WhenAny(done.Task, Task.Delay(30000));
                sw.Stop();

                double rtf = sw.Elapsed.TotalSeconds / audioSeconds;
                _out.WriteLine($"音频 {audioSeconds:F2}s，会话墙钟 {sw.Elapsed.TotalSeconds:F2}s，RTF(上界) = {rtf:F3}");

                Assert.True(rtf < 1.0,
                    $"RTF 上界 {rtf:F3} ≥ 1：解码跟不上实时，滑动窗口方案不成立（需减小窗口、上调节拍或换模型）");
            }
            finally { try { File.Delete(wav); } catch { } }
        }
    }
}
