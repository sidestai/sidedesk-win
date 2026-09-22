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

    public event Action<string>? SentenceRecognized;
    public event Action? Completed;
    public event Action<double>? InputLevel;

    private readonly VoiceSegmenter _segmenter = new();
    private WaveInEvent? _waveIn;
    private Thread? _pump;
    private volatile bool _pumping;

    private readonly object _chainLock = new();
    private Task _chain = Task.CompletedTask;

    private OfflineRecognizer? _recognizer; // 惰性单例：段级串行使用，无需并发保护之外的锁

    public SenseVoiceRecognizer()
    {
        _segmenter.SegmentReady += EnqueueTranscription;
        _segmenter.FrameEnergy += v => InputLevel?.Invoke(v); // 声波动画供源（#84）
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
        try
        {
            _waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4,
            };
            _waveIn.DataAvailable += (_, e) => _segmenter.Feed(e.Buffer, 0, e.BytesRecorded);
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
        if (pump != null && pump.IsAlive)
        {
            try { pump.Join(3000); } catch { }
        }
        _pumping = false;
        try { _segmenter.Flush(); } catch (Exception ex) { Framework.RuntimeLog.Debug("SenseVoice", $"冲刷失败: {ex.Message}"); }

        Task chain;
        lock (_chainLock) chain = _chain;
        // 实测每句 0.2-0.3s：10s 宽限绰绰有余（对比 Whisper 的 20s）
        try { await Task.WhenAny(chain, Task.Delay(10000)).ConfigureAwait(false); }
        catch { }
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
        try { _recognizer?.Dispose(); } catch { }
        _recognizer = null;
    }

    // ---------- 段级转写（串行链保序，与 Whisper 同策略） ----------

    private void EnqueueTranscription(byte[] pcm)
    {
        lock (_chainLock)
        {
            _chain = _chain.ContinueWith(_ => Task.Run(() => Transcribe(pcm)), TaskScheduler.Default).Unwrap();
        }
    }

    private void Transcribe(byte[] pcm)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var rec = EnsureRecognizer();
            // PCM16 → float32（sherpa-onnx 归一化约定 [-1,1]）
            var samples = new float[pcm.Length / 2];
            for (var i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;

            var stream = rec.CreateStream();
            stream.AcceptWaveform(16000, samples);
            rec.Decode(stream);
            var text = stream.Result?.Text?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                Framework.RuntimeLog.Debug("SenseVoice", $"段转写 {sw.ElapsedMilliseconds}ms: {text}");
                SentenceRecognized?.Invoke(text);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("SenseVoice", $"段转写失败: {ex.Message}");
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
