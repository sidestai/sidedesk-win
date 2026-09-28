using System;
using System.Collections.Generic;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using SherpaOnnx;
using Xunit;
using Xunit.Abstractions;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// **SenseVoice 档自带 ITN 的行为守卫**（ADR-0016 Phase 5 的副产品，2026-09-28）。
    ///
    /// <para><b>为什么需要这条</b>：Phase 5 评估过引入 WeTextProcessing 的中文 ITN，
    /// 实测发现那个规则 FST 会把**常用词**一起改掉（<c>一直</c>→<c>1直</c>、<c>十分</c>→<c>10分</c>、
    /// <c>一定</c>→<c>1定</c>，118 个候选里改了 95 个），与"不改用户说的话"这条红线冲突，
    /// 因此**决定不发布**（见 ADR-0016 §8 与 <c>tools/wetext/measured-fst-behavior.txt</c>）。
    /// 而 <c>SenseVoiceRecognizer</c> 里 <c>UseInverseTextNormalization = 1</c> 是硬编码的 ——
    /// 于是当时冒出一个真问题：<b>默认档是不是也有同样的毛病？</b> 这条测试就是那个问题的答案。</para>
    ///
    /// <para><b>结论（本机实测）</b>：模型自带的 ITN 是训练出来的，不是规则 FST，行为好得多 ——
    /// 它照转真数字，且不碰常用词。</para>
    ///
    /// <para><b>阳性对照是必须的</b>：没有"三百二十 → 320"那一条，"常用词没被改"只能证明
    /// 这一档上 ITN 根本没生效（空转）。这条测试同时断言"ITN 确实在动"与"常用词没动"，
    /// 两者缺一不可。</para>
    ///
    /// <para>直接驱动 sherpa-onnx，**不走 <c>SenseVoiceRecognizer</c> 管线**：
    /// 分段器/调度器/水位线都是无关变量，绕开它们才能把"模型 ITN"单独隔离出来。
    /// 需要模型（<c>SIDESK_SENSEVOICE_MODEL_DIR</c>），未就绪时跳过。</para>
    /// </summary>
    [Trait("Category", "Integration")]
    public class SenseVoiceItnBehaviorTests
    {
        private readonly ITestOutputHelper _out;
        public SenseVoiceItnBehaviorTests(ITestOutputHelper output) => _out = output;

        private static string? ModelDir => Environment.GetEnvironmentVariable("SIDESK_SENSEVOICE_MODEL_DIR");
        private static bool ModelAvailable =>
            ModelDir is { Length: > 0 } d
            && File.Exists(Path.Combine(d, "model.int8.onnx"))
            && File.Exists(Path.Combine(d, "tokens.txt"));

        private static byte[] SynthPcm(string text, out string wavPath)
        {
            wavPath = Path.Combine(Path.GetTempPath(), $"sensevoice-itn-{Guid.NewGuid():N}.wav");
            using (var synth = new SpeechSynthesizer())
            {
                synth.SetOutputToWaveFile(wavPath, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                synth.Speak(text);
            }
            return File.ReadAllBytes(wavPath)[44..];
        }

        private static string Decode(byte[] pcm, int useItn)
        {
            var d = ModelDir!;
            var mc = new OfflineModelConfig
            {
                Tokens = Path.Combine(d, "tokens.txt"),
                NumThreads = 4,
                Debug = 0,
                Provider = "cpu",
            };
            mc.SenseVoice.Model = Path.Combine(d, "model.int8.onnx");
            mc.SenseVoice.Language = "zh";
            mc.SenseVoice.UseInverseTextNormalization = useItn;

            using var rec = new OfflineRecognizer(new OfflineRecognizerConfig { ModelConfig = mc });
            var samples = new float[pcm.Length / 2];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;

            using var stream = rec.CreateStream();
            stream.AcceptWaveform(16000, samples);
            rec.Decode(stream);
            return stream.Result?.Text?.Trim() ?? "";
        }

        /// <summary>阳性对照：ITN 必须把中文数字转成阿拉伯数字，否则后面的断言都是空转。</summary>
        [Fact]
        public void 阳性对照_ITN确实在动()
        {
            if (!ModelAvailable) { _out.WriteLine("SKIP: 模型未就绪"); return; }

            var pcm = SynthPcm("这个要三百二十块钱。", out var wav);
            try
            {
                var on = Decode(pcm, 1);
                _out.WriteLine($"use_itn=1 → {on}");
                Assert.Contains("320", on);
            }
            finally { try { File.Delete(wav); } catch { } }
        }

        /// <summary>
        /// 常用词必须原样保留。**这一组就是 WeTextProcessing 那个规则 FST 会改坏的那些词**
        /// —— 换成它的话本测试会红，这正是"不发布"这条决定的守卫形式。
        /// </summary>
        [Theory]
        [InlineData("我一直觉得这个方法十分可靠。", "一直", "十分")]
        [InlineData("这件事一定要按计划办，结果和上次一样。", "一定", "一样")]
        [InlineData("有一点需要注意，这是我们唯一的方案。", "一点", "唯一")]
        public void 常用词_不得被ITN改动(string text, string mustKeep1, string mustKeep2)
        {
            if (!ModelAvailable) { _out.WriteLine("SKIP: 模型未就绪"); return; }

            var pcm = SynthPcm(text, out var wav);
            try
            {
                var on = Decode(pcm, 1);
                _out.WriteLine($"说：{text}\n  use_itn=1 → {on}");
                Assert.Contains(mustKeep1, on);
                Assert.Contains(mustKeep2, on);
            }
            finally { try { File.Delete(wav); } catch { } }
        }
    }
}
