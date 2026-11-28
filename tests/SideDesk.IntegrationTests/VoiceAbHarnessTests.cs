using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Voice;
using Xunit;
using Xunit.Abstractions;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// 语音 A/B 对比的 **SideDesk 侧量测台**（ADR-0014 / <c>docs/voice-wechat-gap.md</c>）。
    ///
    /// <para>它不做断言——这是**测量**，不是回归。产出是逐条 TSV，喂给 <c>tools/voice-ab/cer.ps1</c>
    /// 算 CER，并填进差距报告。唯一会让它失败的是"压根没跑起来"。</para>
    ///
    /// <para><b>为什么走 <see cref="SenseVoiceRecognizer.StartStream"/> 而不是驱动 UI</b>：
    /// 应用里麦克风路径与手机远程路径共用同一个分段器与同一套流式管线，喂裸 PCM 拿到的识别行为
    /// 与真说话完全一致，但**可复现**。代价是测不到注入/粘贴（那是 UX 层，由手工验收覆盖）。</para>
    ///
    /// <para><b>两条测法上的讲究（不这么做数字会骗人）</b>：</para>
    /// <list type="number">
    /// <item><b>实时喂入</b>（<see cref="RealtimePcmStream"/>）：直接把整个 PCM 塞进 MemoryStream 会让
    /// 引擎以远超实时的速度读完，"第一个字出现用了多久"就变成了纯处理耗时，而不是用户感知的延迟。
    /// 按 1× 释放字节后，<c>firstTextMs</c> 才是"从开口到看见第一个字"。</item>
    /// <item><b>复用识别器实例</b>：<c>EnsureRecognizer()</c> 是实例级惰性加载，每次 <c>new</c> 都要重新吃进
    /// 228MB 模型（约 2~3s）。所以先跑一遍热身再测，否则每条语料的 <c>firstTextMs</c> 里都掺着模型加载时间。</item>
    /// </list>
    ///
    /// <para>语料由 <c>tools/voice-ab/make-corpus.ps1</c> 生成。环境变量
    /// <c>SIDESK_VOICE_AB_CORPUS</c> 指向语料目录（含 <c>ground-truth.tsv</c>），
    /// <c>SIDESK_SENSEVOICE_MODEL_DIR</c> 指向模型；两者缺一即跳过。</para>
    /// </summary>
    [Trait("Category", "Integration")]
    public class VoiceAbHarnessTests
    {
        private readonly ITestOutputHelper _out;

        public VoiceAbHarnessTests(ITestOutputHelper output) => _out = output;

        private static string? CorpusDir => Environment.GetEnvironmentVariable("SIDESK_VOICE_AB_CORPUS");

        private static bool Ready =>
            !string.IsNullOrWhiteSpace(CorpusDir)
            && File.Exists(Path.Combine(CorpusDir, "ground-truth.tsv"))
            && Environment.GetEnvironmentVariable("SIDESK_SENSEVOICE_MODEL_DIR") is { Length: > 0 } m
            && File.Exists(Path.Combine(m, "model.int8.onnx"));

        [Fact]
        public async Task 逐条语料测量_输出TSV()
        {
            if (!Ready)
            {
                _out.WriteLine("SKIP: 需要 SIDESK_VOICE_AB_CORPUS 与 SIDESK_SENSEVOICE_MODEL_DIR");
                return;
            }

            var dir = CorpusDir!;
            var clips = new List<(string File, byte[] Pcm)>();
            foreach (var line in File.ReadAllLines(Path.Combine(dir, "ground-truth.tsv")))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var parts = line.Split('\t', 2);
                if (parts.Length < 2) continue;
                var wav = Path.Combine(dir, parts[0]);
                if (!File.Exists(wav)) { _out.WriteLine($"MISSING\t{parts[0]}"); continue; }
                clips.Add((parts[0], ReadWavPcm(wav)));
            }
            Assert.NotEmpty(clips);

            // 模型只加载一次（见类注释第 2 条）。
            // 热身用**合成信号**而不是 clips[0]：拿被测语料自己热身会把模型加载与上一轮的残留状态
            // 混进测量里——实测表现为"排在第一位的语料识别结果整个垮掉、排后面的正常"，
            // 而且第一字延迟小得反常（早于音频里的语音起点），是上一轮快照漏进了本轮。
            using var recognizer = new SenseVoiceRecognizer();
            _out.WriteLine("# 热身（合成信号，结果丢弃）…");
            await RunOnceAsync(recognizer, SyntheticWarmup(seconds: 2));

            _out.WriteLine("file\ttext\taudioSec\twallSec\tsnapshots\trewrites\tfirstTextMs\tsettleMs\tendedMs\tstopMs");
            foreach (var (file, pcm) in clips)
            {
                var r = await RunOnceAsync(recognizer, pcm);
                _out.WriteLine($"{file}\t{r.Text}\t{r.AudioSec:F2}\t{r.WallSec:F2}\t{r.Snapshots}\t{r.Rewrites}\t{r.FirstTextMs:F0}\t{r.SettleMs:F0}\t{r.EndedMs:F0}\t{r.StopMs:F0}");
            }
        }

        /// <summary>
        /// 合成热身信号：一段带幅度起伏的 440Hz 音（不是静音，否则模型不会被真正调用；
        /// 也不是被测语料，避免污染测量）。
        /// </summary>
        private static byte[] SyntheticWarmup(int seconds)
        {
            int n = 16000 * seconds;
            var b = new byte[n * 2];
            for (int i = 0; i < n; i++)
            {
                double env = 0.3 + 0.7 * Math.Abs(Math.Sin(2 * Math.PI * 4 * i / 16000.0));   // 4Hz 音节起伏
                short v = (short)(3000 * env * Math.Sin(2 * Math.PI * 440 * i / 16000.0));
                b[i * 2] = (byte)(v & 0xFF);
                b[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }
            return b;
        }

        /// <summary>单轮会话的产出</summary>
        private sealed record RunResult(
            string Text, double AudioSec, double WallSec, int Snapshots, int Rewrites,
            double FirstTextMs, double SettleMs, double EndedMs, double StopMs);

        /// <summary>
        /// 跑一轮完整会话：实时速率喂入，量出墙钟、首字延迟、收尾耗时与回改次数。
        /// </summary>
        private static async Task<RunResult> RunOnceAsync(SenseVoiceRecognizer recognizer, byte[] pcm)
        {
            double audioSec = pcm.Length / 2.0 / 16000.0;
            var snaps = new List<(double Ms, VoiceTranscript T)>();
            var done = new TaskCompletionSource();
            var sw = new Stopwatch();
            double first = -1;
            double endedMs = -1;
            double stopMs = -1;
            string lastText = "";

            void OnTranscript(VoiceTranscript t)
            {
                double ms = sw.Elapsed.TotalMilliseconds;
                lock (snaps)
                {
                    snaps.Add((ms, t));
                    if (first < 0 && t.Text.Length > 0) first = ms;
                    lastText = t.Text;
                }
            }
            void OnCompleted() => done.TrySetResult();

            recognizer.TranscriptChanged += OnTranscript;
            recognizer.Completed += OnCompleted;
            try
            {
                bool paced = Environment.GetEnvironmentVariable("SIDESK_VOICE_AB_UNPACED") == null;
                var stream = new RealtimePcmStream(pcm, 16000, realtime: paced);
                sw.Start();
                recognizer.StartStream(stream);

                // 必须等音频**放完**再 StopAsync：StopAsync 里的 pump.Join(3000) 只是宽限期，
                // 它假定"调用时音频已经结束"（应用里麦克风/手机流先停，泵随即自然退出）。
                // 提前停会把泵切断在三秒处——症状是识别结果被截断且墙钟短于音频时长，
                // 而且不报错。这里的等待把该前提显式化。
                await stream.Ended.WaitAsync(TimeSpan.FromSeconds(pcm.Length / 2.0 / 16000.0 + 30));
                if (!paced) await Task.Delay(300);   // 非实时：给解码链一点时间追上再收尾
                endedMs = sw.Elapsed.TotalMilliseconds;

                // 让泵线程自行退出后再 StopAsync。StopAsync 的 pump.Join(3000) 在泵仍存活时会**等满 3 秒**，
                // 而泵从"读到 0"到"线程结束"之间有一瞬间——不等这一下，测出的 stopMs 里会掺进 3 秒假开销。
                // 应用里不存在这个问题：麦克风路径没有泵，手机路径停流与 StopAsync 之间隔着一次用户操作。
                await Task.Delay(250);

                var stopSw = Stopwatch.StartNew();
                await recognizer.StopAsync();
                stopSw.Stop();
                stopMs = stopSw.Elapsed.TotalMilliseconds;

                await Task.WhenAny(done.Task, Task.Delay(60000));
                sw.Stop();
            }
            finally
            {
                recognizer.TranscriptChanged -= OnTranscript;
                recognizer.Completed -= OnCompleted;
            }

            List<(double Ms, VoiceTranscript T)> copy;
            lock (snaps) copy = new List<(double, VoiceTranscript)>(snaps);

            return new RunResult(
                lastText, audioSec, sw.Elapsed.TotalSeconds, copy.Count, CountRewrites(copy),
                first,
                // 收尾耗时：最后一段音频送完之后，还要多久文本才定稿（实时喂入下 = 墙钟 − 音频时长）
                Math.Max(0, (sw.Elapsed.TotalSeconds - audioSec) * 1000),
                endedMs, stopMs);
        }

        /// <summary>
        /// 数"回改"发生了几次：相邻快照中，**已经显示出来的文本被改掉了**（不是纯追加）。
        ///
        /// <para>判据只有两条：① 已定稿前缀退回去了（动到了声明过不再动的部分）；
        /// ② 新文本不以旧文本为前缀（说明前面显示过的字被改写）。纯追加不算回改。</para>
        ///
        /// <para>这是"能不能回改"的可量化代理指标——微信侧对应的埋点是 <c>reedited</c>。
        /// <b>读数时要知情</b>：段末的权威替换（<c>SealSegment</c> 用整段结果覆盖临时块累积）
        /// 也会落进这个计数，它与"说话中途改口"是两回事。报告里两个数一起给：
        /// 回改次数与快照数，读者自行判断。</para>
        /// </summary>
        private static int CountRewrites(List<(double Ms, VoiceTranscript T)> snaps)
        {
            int n = 0;
            for (int i = 1; i < snaps.Count; i++)
            {
                var prev = snaps[i - 1].T;
                var cur = snaps[i].T;
                if (cur.CommittedLength < prev.CommittedLength) { n++; continue; }
                if (!cur.Text.StartsWith(prev.Text, StringComparison.Ordinal)) n++;
            }
            return n;
        }

        /// <summary>
        /// 按 RIFF 块结构取裸 PCM，**不假设头就是 44 字节**。
        ///
        /// <para>语料是 <c>make-corpus.ps1</c> 拼的规范头（44 字节），但这里仍走真解析：
        /// 一旦有人把语料换成"从某处下下来的 wav"（很可能带 LIST/INFO 之类的元数据块），
        /// 定长切片会把元数据当音频喂进识别器——**而且结果还是一段看起来像样的文本**，
        /// 不会报错。这类故障只能靠"解析 + 大声失败"挡住。</para>
        /// </summary>
        private static byte[] ReadWavPcm(string path)
        {
            var d = File.ReadAllBytes(path);
            if (d.Length < 44 || System.Text.Encoding.ASCII.GetString(d, 0, 4) != "RIFF"
                || System.Text.Encoding.ASCII.GetString(d, 8, 4) != "WAVE")
            {
                throw new InvalidDataException($"{Path.GetFileName(path)} 不是 RIFF/WAVE 文件");
            }

            int rate = 0;
            int off = 12;
            while (off + 8 <= d.Length)
            {
                var id = System.Text.Encoding.ASCII.GetString(d, off, 4);
                uint size = BitConverter.ToUInt32(d, off + 4);
                int body = off + 8;

                if (id == "fmt ") rate = (int)BitConverter.ToUInt32(d, body + 4);
                else if (id == "data")
                {
                    if (rate <= 0) throw new InvalidDataException($"{Path.GetFileName(path)} 的 data 块出现在 fmt 之前");
                    // 长度字段不可信，两种情况都要兜住：
                    //   ① 未回填的占位值（0 或 0xFFFFFFxx）——服务端流式写头、或被中断的录音；
                    //   ② 声称的长度超过实际剩余字节。
                    // 一律按"实际有多少取多少"，否则一段完好的音频会因为头里的一个数字而读不出来。
                    long avail = d.Length - body;
                    int len = size > 0 && size <= avail ? (int)size : (int)avail;
                    if (len <= 0) throw new InvalidDataException($"{Path.GetFileName(path)} 的 data 块为空");
                    var pcm = new byte[len];
                    Array.Copy(d, body, pcm, 0, len);
                    return pcm;
                }

                off = body + (int)size + ((int)size & 1);
            }
            throw new InvalidDataException($"{Path.GetFileName(path)} 未找到 data 块");
        }

        /// <summary>
        /// 以**真实速率**释放 PCM（16000 样本/秒 × 2 字节）。引擎读到的是与麦克风同样的节奏，
        /// 于是墙钟时间就等于"说话的时长"，首字延迟才具有用户意义。
        /// </summary>
        private sealed class RealtimePcmStream : Stream
        {
            private readonly byte[] _pcm;
            private readonly int _bytesPerSecond;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private readonly TaskCompletionSource _ended = new();
            private int _pos;

            /// <param name="realtime">
            /// true = 按真实速率释放（测**延迟**用）；false = 一次性放开（测**精度**用）。
            /// 精度与延迟必须分开测：实时模式下解码链的时序会随机器状态波动，
            /// 收尾可能排不空、末段文本丢失——同一份音频同一份配置会跑出不同结果。
            /// 快速喂入把时序这个变量彻底去掉，CER 才可复现。
            /// </param>
            public RealtimePcmStream(byte[] pcm, int sampleRate, bool realtime = true)
            {
                _pcm = pcm;
                _bytesPerSecond = realtime ? sampleRate * 2 : int.MaxValue;
            }

            /// <summary>全部字节已交付且读取方已见到流结束（Read 返回 0）时完成。</summary>
            public Task Ended => _ended.Task;

            public override int Read(byte[] buffer, int offset, int count)
            {
                while (true)
                {
                    int released = (int)(_clock.Elapsed.TotalSeconds * _bytesPerSecond);
                    int avail = Math.Min(released, _pcm.Length) - _pos;
                    if (avail > 0)
                    {
                        int n = Math.Min(avail, count);
                        Array.Copy(_pcm, _pos, buffer, offset, n);
                        _pos += n;
                        return n;
                    }
                    if (_pos >= _pcm.Length)
                    {
                        _ended.TrySetResult();   // 泵拿到 0 即退出循环
                        return 0;
                    }
                    Thread.Sleep(10);            // 还没到释放时刻，等
                }
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _pcm.Length;
            public override long Position { get => _pos; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
