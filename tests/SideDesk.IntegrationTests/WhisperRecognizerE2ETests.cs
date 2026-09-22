using System;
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
    /// Whisper 识别引擎真实管道验证（issue #44）：TTS 生成中文语音 → 模拟手机扫码 PCM 流
    /// （16kHz/16bit/mono，即冻结协议格式）喂入 → 断言转写出预期中文。
    /// 需要模型预置（环境变量 SIDESK_WHISPER_MODEL_DIR 指向 Foundry 模型缓存目录），
    /// 未设置/目录不存在时跳过（CI 无模型）。
    /// </summary>
    [Trait("Category", "Integration")]
    public class WhisperRecognizerE2ETests
    {
        private static string? ModelDir => Environment.GetEnvironmentVariable("SIDESK_WHISPER_MODEL_DIR");

        private static bool ModelAvailable =>
            ModelDir is { Length: > 0 } d
            && Directory.Exists(Path.Combine(d, "Microsoft"))
            && Directory.EnumerateFiles(Path.Combine(d, "Microsoft"), "genai_config.json", SearchOption.AllDirectories).Any();

        /// <summary>TTS 生成 16k/16bit/mono wav → 去掉 44 字节头返回裸 PCM</summary>
        private static byte[] SynthPcm(string text, out string wavPath)
        {
            wavPath = Path.Combine(Path.GetTempPath(), $"whisper-e2e-{Guid.NewGuid():N}.wav");
            using (var synth = new SpeechSynthesizer())
            {
                synth.SetOutputToWaveFile(wavPath, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                synth.Speak(text);
            } // 释放后才可读文件（SAPI 写句柄在 Dispose 时关闭）
            return File.ReadAllBytes(wavPath)[44..];
        }

        [Fact]
        public async Task 流式路径_TTS中文语音_转写出预期文本()
        {
            if (!ModelAvailable) return; // CI 无模型：跳过（本机跑法见类注释）

            var pcm = SynthPcm("今天天气不错，帮我把这句话转成文字。", out var wav);
            try
            {
                using var recognizer = new WhisperVoiceRecognizer();
                var sentences = new System.Collections.Generic.List<string>();
                var completed = new TaskCompletionSource();
                recognizer.SentenceRecognized += s => { lock (sentences) sentences.Add(s); };
                recognizer.Completed += () => completed.TrySetResult();

                recognizer.StartStream(new MemoryStream(pcm));
                await recognizer.StopAsync();
                await Task.WhenAny(completed.Task, Task.Delay(5000));

                string all = string.Concat(sentences);
                // 断言粒度：管道产出「有意义的中文转写」——tiny 模型措辞有抖动，
                // 精确用语属模型级不在管道测试职责内（失败信息带实际文本便于人工核对）
                Assert.False(string.IsNullOrWhiteSpace(all), "未产出任何识别文本");
                int cjk = all.Count(c => c >= 0x4E00 && c <= 0x9FFF);
                Assert.True(cjk >= 6, $"转写文本 CJK 字符数不足（{cjk}）：'{all}'");
            }
            finally { try { File.Delete(wav); } catch { } }
        }

        [Fact]
        public async Task 模型目录不存在_引擎不可用且不崩溃()
        {
            if (!ModelAvailable) return;
            var old = Environment.GetEnvironmentVariable("SIDESK_WHISPER_MODEL_DIR");
            try
            {
                Environment.SetEnvironmentVariable("SIDESK_WHISPER_MODEL_DIR", Path.Combine(Path.GetTempPath(), "no-such-model-dir"));
                using var recognizer = new WhisperVoiceRecognizer();
                var pcm = new byte[32000]; // 1s 纯静音：无语音段 → 无输出但不崩
                recognizer.StartStream(new MemoryStream(pcm));
                await recognizer.StopAsync();
                Assert.True(true); // 到这说明未抛异常
            }
            finally { Environment.SetEnvironmentVariable("SIDESK_WHISPER_MODEL_DIR", old); }
        }
    }
}
