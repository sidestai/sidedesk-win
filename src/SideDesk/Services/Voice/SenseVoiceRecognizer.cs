using System.Diagnostics;
using System.IO;
using NAudio.Wave;
using SherpaOnnx;

namespace SideDesk.Services.Voice;

/// <summary>
/// SenseVoice 引擎实现（五家横评冠军：240MB int8 / 0.2s 每句 / ITN+标点原生 / 中英粤日韩）：
/// - 架构与 Whisper 实现同构（NAudio 采集 16k/16bit/mono → VoiceSegmenter 能量分段 → 段级离线转写），
///   SenseVoice 同为非流式模型——段级批量是与 SAPI 既有 UX 对齐的唯一正确姿势
/// - 推理走 sherpa-onnx 官方 .NET 绑定（org.k2fsa.sherpa.onnx + win-x64 原生包），离线零网络
/// - 模型目录 {BaseDirectory}/models/sensevoice/（model.int8.onnx + tokens.txt）；
///   SIDESK_SENSEVOICE_MODEL_DIR 环境变量覆盖（开发/测试缝隙，与 Whisper 的 ADR-0003 模式一致）
/// - language="zh" + use_itn=true（实测：TXT 大小写规范保留；副作用"一个"→"1个"可接受）
///
/// <para><b>流式扩展（ADR-0014，微信化）</b>：SenseVoice 是 <see cref="OfflineRecognizer"/>——
/// 没有帧同步的流式解码能力，因此"边说边出字"由**滑动窗口重解码**在本地模拟：
/// 段内按临时边界切块（权威，去重叠合并）＋ 块内按节拍重解当前窗口（未定稿，可整体替换）。
/// 两路结果都汇入 <see cref="VoiceStabilizer"/> 的水位线，对上层只暴露单调演进的
/// <see cref="TranscriptChanged"/> 快照；整段结束时用引擎的权威结果覆盖本段，抹平切分误差。</para>
/// </summary>
public sealed class SenseVoiceRecognizer : IVoiceRecognizer
{
    /// <summary>模型根目录（工厂静态预检与运行期共用）。</summary>
    internal static string ModelDir =>
        Environment.GetEnvironmentVariable("SIDESK_SENSEVOICE_MODEL_DIR")
        ?? Path.Combine(AppContext.BaseDirectory, "models", "sensevoice");

    public string Name => "sensevoice";

    /// <summary>工厂已用 IsModelPresent 预检；识别器惰性创建（首次说话才加载 240MB，避免拖慢启动）</summary>
    public bool IsAvailable => true;

    /// <summary>支持流式中间结果：本引擎走滑动窗口重解码 + 水位线归并（ADR-0014）</summary>
    public bool SupportsPartialResults => true;

    public event Action<string>? SentenceRecognized;
    public event Action<VoiceTranscript>? TranscriptChanged;
    public event Action? Completed;
    public event Action<double>? InputLevel;

    private readonly VoiceSegmenter _segmenter;


    private WaveInEvent? _waveIn;
    private Thread? _pump;
    private volatile bool _pumping;
    /// <summary>会话录音（仅 SIDESK_VOICE_CAPTURE_DIR 设置时非 null）：为真人语音语料库留档</summary>
    private VoiceSessionRecorder? _capture;
    /// <summary>麦克风增益归一化：产品控制不了用户麦克风电平，过轻的输入会同时坑分段器与模型</summary>
    private readonly MicGainNormalizer _gain = new();
    /// <summary>语音活动检测（ADR-0015）：取代分段器写死的宽带能量阈值</summary>
    private readonly SpeechVad _vad = new();
    /// <summary>谱减降噪（ADR-0015）：最保守的一环，只做有限衰减</summary>
    private readonly SpeechNoiseSuppressor _ns = new();

    // ---- 流式管线（ADR-0014）：调度器串行化解码，窗口管音频，状态机管文本 ----
    private readonly VoiceDecodeScheduler _scheduler = new();
    private readonly VoiceStabilizer _stabilizer = new();
    private readonly VoicePartialWindow _window = new(
        Framework.Tuning.Int("voice", "stream.decodeIntervalMs", 400),
        Framework.Tuning.Int("voice", "stream.hotZoneMs", 1500),
        Framework.Tuning.Int("voice", "stream.maxWindowMs", 8000));

    private OfflineRecognizer? _recognizer; // 惰性单例：段级串行使用，无需并发保护之外的锁

    public SenseVoiceRecognizer()
    {
        _segmenter = new VoiceSegmenter(_vad);   // VAD 未收敛时自动回落能量判据（ADR-0015）
        _segmenter.SegmentReady += EnqueueTranscription;
        _segmenter.FrameEnergy += v => InputLevel?.Invoke(v); // 声波动画供源（#84）

        // 流式接线：事件都在分段器的 _lock 内、音频线程上触发——处理器只做入队/追加，禁止解码
        _segmenter.SpeechStarted += () => _window.OnSpeechStart();
        _segmenter.SpeechFrame += f => _window.Feed(f, f.Length);
        _segmenter.ProvisionalSegmentReady += OnProvisionalBoundary;
        _window.DecodeRequested += (pcm, rev) => _scheduler.EnqueuePartial(
            ct => Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var text = DecodePcm(pcm);
                _window.ReportDecodeCost(sw.ElapsedMilliseconds);
                if (ct.IsCancellationRequested) return;   // 已被新定稿作废：不写回
                if (text.Length > 0 && _stabilizer.ApplyPartial(text, rev)) Publish();
            }, ct));
    }

    /// <summary>模型与词表是否随包就位（廉价文件探测，工厂决策用）。</summary>
    public static bool IsModelPresent()
    {
        try
        {
            return File.Exists(Path.Combine(ModelDir, "model.int8.onnx"))
                && File.Exists(Path.Combine(ModelDir, "tokens.txt"));
        }
        catch { return false; }
    }

    // ---------- 会话生命周期（与 WhisperVoiceRecognizer 同构） ----------

    public void StartMic()
    {
        _segmenter.Reset();
        _stabilizer.Reset();
        _window.Reset();
        _scheduler.CancelPartials();
        _gain.Reset();          // 重新起算电平估计：麦克风可能换了/音量可能被调过
        _ns.Reset();            // 降噪增益回到透明（噪声底保留）
        // VAD 的复位在 _segmenter.Reset() 里一并进行
        try
        {
            _waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4,
            };
            _waveIn.DataAvailable += (_, e) =>
            {
                // 顺序有讲究：① 先留档**原始**音频（语料要的是麦克风原样，微信那侧也是这个信号）；
                // ② 再归一化；③ 最后喂分段器。反过来会把放大后的音频写进语料，之后无法还原真实电平。
                _capture?.Append(e.Buffer, 0, e.BytesRecorded);
                // ② 降噪用**上一帧**的 VAD 判决更新噪声估计——降噪在 VAD 上游，这是标准的一帧闭环
                _ns.Process(e.Buffer, 0, e.BytesRecorded, _vad.IsSpeechLastFrame);
                _gain.Process(e.Buffer, 0, e.BytesRecorded);
                _segmenter.Feed(e.Buffer, 0, e.BytesRecorded);
            };
            _capture = VoiceSessionRecorder.TryStart(16000, 1, 16);
            _waveIn.StartRecording();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("SenseVoice", $"麦克风启动失败: {ex.Message}");
            StopMic();
            throw new InvalidOperationException("麦克风启动失败：" + ex.Message, ex);
        }
    }

    public void StartStream(Stream pcm)
    {
        _segmenter.Reset();
        _stabilizer.Reset();
        _window.Reset();
        _scheduler.CancelPartials();
        _gain.Reset();          // 远程流的电平与本地麦克风可能差很多，不能沿用上一轮
        _ns.Reset();            // 降噪增益回到透明（噪声底与电平一样保留）
        _pumping = true;
        _pump = new Thread(() =>
        {
            var buf = new byte[3200];
            try
            {
                while (_pumping)
                {
                    int n = pcm.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    _ns.Process(buf, 0, n, _vad.IsSpeechLastFrame);
                    _gain.Process(buf, 0, n);
                    _segmenter.Feed(buf, 0, n);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug("SenseVoice", $"远程流泵结束: {ex.Message}");
            }
        })
        { IsBackground = true, Name = "SenseVoiceStreamPump" };
        _pump.Start();
    }

    public async Task StopAsync()
    {
        StopMic();
        var pump = _pump;
        // 顺序不可换：先等泵自然排空（流 Complete 后 Read 返回 0 自行退出），
        // 立刻置 _pumping=false 会切断它、丢掉尾部音频（手机路径实测复现过）
        if (pump != null && pump.IsAlive)
        {
            try { pump.Join(3000); } catch { }
        }
        _pumping = false;
        try { _segmenter.Flush(); } catch (Exception ex) { Framework.RuntimeLog.Debug("SenseVoice", $"冲刷失败: {ex.Message}"); }

        // 等解码链排空（尾段/窗口都算完），再做最后一次定稿
        // 实测每句 0.2-0.3s：15s 宽限绰绰有余（对比 Whisper 的 20s）
        var drained = await _scheduler.DrainAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!drained)
            Framework.RuntimeLog.Warn("SenseVoice", "收尾超时：解码链未在 15s 内排空，可能有尾部文本未落地");

        var final = _stabilizer.Seal();
        try { TranscriptChanged?.Invoke(final); } catch (Exception ex) { Framework.RuntimeLog.Warn("SenseVoice", $"快照回调异常: {ex.Message}"); }

        // 会话录音收尾：把最终识别文本与音频一并落盘。放在这里而不是 StopMic，
        // 是因为文本要到 Seal 之后才定稿——同源留档才能直接拿去做 CER。
        var capture = _capture;
        _capture = null;
        if (capture != null)
        {
            capture.Finish(final.Text);
            capture.Dispose();
        }

        Completed?.Invoke();
    }

    private void StopMic()
    {
        var w = _waveIn;
        _waveIn = null;
        if (w == null) return;
        try { w.StopRecording(); } catch { }
        try { w.Dispose(); } catch { }
    }

    public void Dispose()
    {
        StopMic();
        _pumping = false;
        _scheduler.Dispose();
        // 未走 StopAsync 就释放（异常/切引擎）时，仍把已录到的音频收成可读文件
        var capture = _capture;
        _capture = null;
        capture?.Dispose();
        try { _recognizer?.Dispose(); } catch { }
        _recognizer = null;
    }

    // ---------- 段级转写（串行链保序）与流式三路 ----------

    /// <summary>临时边界：该处音频已由滑动窗口切出，解码后并入本段已定稿部分（权威）。</summary>
    private void OnProvisionalBoundary(byte[] pcm)
    {
        _scheduler.CancelPartials();          // 权威结果优先：作废在途的窗口解码
        _window.OnBoundary();                 // 窗口从边界重新起算
        _scheduler.EnqueueFinal(_ => Task.Run(() =>
        {
            var text = DecodePcm(pcm);
            if (text.Length > 0 && _stabilizer.CommitChunk(text)) Publish();
        }));
    }

    /// <summary>整段定稿（既有 SegmentReady 语义不变）：权威结果整体替换本段的临时累积。</summary>
    private void EnqueueTranscription(byte[] pcm)
    {
        _scheduler.CancelPartials();
        _window.OnBoundary();
        _scheduler.EnqueueFinal(_ => Task.Run(() =>
        {
            var text = DecodePcm(pcm);
            if (text.Length == 0) return;
            if (_stabilizer.SealSegment(text)) Publish();
            SentenceRecognized?.Invoke(text);   // 兼容通道：非流式消费方（SAPI 档同款语义）
        }));
    }

    private void Publish()
    {
        try { TranscriptChanged?.Invoke(_stabilizer.Current); }
        catch (Exception ex) { Framework.RuntimeLog.Warn("SenseVoice", $"快照回调异常: {ex.Message}"); }
    }

    /// <summary>PCM16 → 文本（定稿与中间结果共用；调用方保证串行，见 VoiceDecodeScheduler）。</summary>
    private string DecodePcm(byte[] pcm)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (pcm.Length < 2) return "";
            var rec = EnsureRecognizer();
            // PCM16 → float32（sherpa-onnx 归一化约定 [-1,1]）
            var samples = new float[pcm.Length / 2];
            for (var i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;

            var stream = rec.CreateStream();
            stream.AcceptWaveform(16000, samples);
            rec.Decode(stream);
            var text = stream.Result?.Text?.Trim() ?? "";
            if (text.Length > 0)
                Framework.RuntimeLog.Debug("SenseVoice", $"{pcm.Length / 32}ms 音频解码 {sw.ElapsedMilliseconds}ms: {text}");
            return text;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("SenseVoice", $"解码失败: {ex.Message}");
            return "";
        }
    }

    private OfflineRecognizer EnsureRecognizer()
    {
        if (_recognizer != null) return _recognizer;
        var sw = Stopwatch.StartNew();
        // C# 绑定为字段型配置（非属性），UseItn 字段名 UseInverseTextNormalization（int：1=开）
        var modelConfig = new OfflineModelConfig
        {
            Tokens = Path.Combine(ModelDir, "tokens.txt"),
            NumThreads = 4,
            Debug = 0,
            Provider = "cpu",
        };
        modelConfig.SenseVoice.Model = Path.Combine(ModelDir, "model.int8.onnx");
        modelConfig.SenseVoice.Language = "zh";
        modelConfig.SenseVoice.UseInverseTextNormalization = 1;
        _recognizer = new OfflineRecognizer(new OfflineRecognizerConfig { ModelConfig = modelConfig });
        Framework.RuntimeLog.Info("SenseVoice", $"识别器就绪（模型加载 {sw.ElapsedMilliseconds}ms）");
        return _recognizer;
    }
}
