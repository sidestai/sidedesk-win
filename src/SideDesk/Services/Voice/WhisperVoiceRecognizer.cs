using System.Diagnostics;
using System.IO;
using Microsoft.AI.Foundry.Local;
using NAudio.Wave;

namespace SideDesk.Services.Voice;

/// <summary>
/// Whisper 引擎实现（issue #44，Foundry Local 本地离线识别，whisper-tiny 随安装包分发）：
/// - 本地麦克风：NAudio WaveInEvent 采集 16kHz/16bit/mono → 能量分段器 → 段级批量转写
/// - 外部流：后台泵读取冻结协议 PCM（手机扫码中继）→ 同一分段/转写链路
/// - 段级转写而非实时流：Foundry Local 2.0.1 的 LiveAudioTranscriptionSession 实测不可用
///   （半成品，官方标注 real-time 为 planned），TranscribeAudioAsync 为已验证稳定路径；
///   句粒度与 SAPI 既有 UX 对齐，尾段在 StopAsync 冲刷不丢（issue #44 实测记录）
/// - 模型预置：运行时从 {BaseDirectory}/models 读取（随包分发，全新装机离线可用——实测 IsCached
///   由文件系统扫描判定，不需要任何联网注册）；Language 必须设 "zh"，否则触发 Whisper 翻译行为
/// </summary>
public sealed class WhisperVoiceRecognizer : IVoiceRecognizer
{
    private const string ModelAlias = "whisper-tiny";

    /// <summary>模型目录：随包位置 {BaseDirectory}/models；环境变量 SIDESK_WHISPER_MODEL_DIR 覆盖（开发/集成测试缝隙，ADR-0003 模式）</summary>
    internal static string ModelRoot =>
        Environment.GetEnvironmentVariable("SIDESK_WHISPER_MODEL_DIR")
        ?? Path.Combine(AppContext.BaseDirectory, "models");
    private static readonly string TempDir = Path.Combine(Path.GetTempPath(), "SideDesk", "voice");

    public string Name => "whisper";

    /// <summary>工厂已用 IsModelPresent 预检模型与原生运行时；实例创建成功即视为可用（运行期初始化失败会留日志）</summary>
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

    public WhisperVoiceRecognizer()
    {
        _segmenter.SegmentReady += EnqueueTranscription;
        _segmenter.FrameEnergy += v => InputLevel?.Invoke(v); // 声波动画供源（#84）
    }

    // ---------- 可用性（工厂静态预检：廉价、无副作用） ----------

    /// <summary>模型文件是否随包就位（扫描 Microsoft/openai-whisper-tiny-* 任意版本目录下的标记文件）</summary>
    public static bool IsModelPresent()
    {
        try
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "foundry_local.dll"))) return false; // 原生运行时随包检查
            var msDir = Path.Combine(ModelRoot, "Microsoft");
            if (!Directory.Exists(msDir)) return false;
            return Directory.EnumerateFiles(msDir, "genai_config.json", SearchOption.AllDirectories).Any();
        }
        catch { return false; }
    }

    // ---------- 会话生命周期 ----------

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
            Framework.RuntimeLog.Warn("Whisper", $"麦克风启动失败: {ex.Message}");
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
                    int n = pcm.Read(buf, 0, buf.Length); // 阻塞读；流 Complete 后返回 0 = 流尾
                    if (n <= 0) break;
                    _segmenter.Feed(buf, 0, n);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug("Whisper", $"远程流泵结束: {ex.Message}");
            }
        })
        { IsBackground = true, Name = "WhisperStreamPump" };
        _pump.Start();
    }

    /// <summary>停止采集 → 冲刷尾段（最后一句不丢）→ 等待全部转写完成 → Completed</summary>
    public async Task StopAsync()
    {
        StopMic();
        // 远程流泵：先等自然排空（流 Complete 后 Read 返回 0 自行退出）——
        // 立刻置 _pumping=false 会在泵读完剩余音频前切断它，丢掉尾部音频（手机路径实测复现）
        var pump = _pump;
        if (pump != null && pump.IsAlive)
        {
            try { pump.Join(3000); } catch { }
        }
        _pumping = false; // 兜底：流未 Complete 等异常路径强制结束
        try { _segmenter.Flush(); } catch (Exception ex) { Framework.RuntimeLog.Debug("Whisper", $"冲刷失败: {ex.Message}"); }

        Task chain;
        lock (_chainLock) chain = _chain;
        try { await Task.WhenAny(chain, Task.Delay(20000)).ConfigureAwait(false); } // 尾段转写宽限 20s
        catch { /* 单段失败已在转写内记录，不阻断收尾 */ }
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

    // ---------- 段级转写（串行链保序：多段并发会乱序且争 CPU） ----------

    private void EnqueueTranscription(byte[] pcm)
    {
        lock (_chainLock)
        {
            _chain = _chain.ContinueWith(_ => TranscribeAsync(pcm), TaskScheduler.Default).Unwrap();
        }
    }

    private async Task TranscribeAsync(byte[] pcm)
    {
        string? wavPath = null;
        try
        {
            var client = await EnsureClientAsync().ConfigureAwait(false);
            Directory.CreateDirectory(TempDir);
            wavPath = Path.Combine(TempDir, $"seg-{Guid.NewGuid():N}.wav");
            await File.WriteAllBytesAsync(wavPath, BuildWav(pcm)).ConfigureAwait(false);

            var sw = Stopwatch.StartNew();
            var result = await client.TranscribeAudioAsync(wavPath, null).ConfigureAwait(false);
            var text = (result?.Text ?? "").Trim();
            Framework.RuntimeLog.Debug("Whisper", $"段转写 {pcm.Length / 32}ms 音频耗时 {sw.ElapsedMilliseconds}ms → {(text.Length > 0 ? text : "<空>")}");
            if (text.Length > 0) SentenceRecognized?.Invoke(text);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Whisper", $"段转写失败: {ex.Message}");
        }
        finally
        {
            if (wavPath != null) { try { File.Delete(wavPath); } catch { } }
        }
    }

    // ---------- 模型初始化（进程内一次，多窗口共享） ----------

#pragma warning disable CS0618 // OpenAIAudioClient 已弃用（建议 new AudioSession(model)）：新 API 为低层 Item/Request 形态，
    // 且其实时流路径实测不可用；此处按段复用批量转写客户端，弃用警告可接受（升级时随 SDK 一起评估）
    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static Task? _initTask;
    private static OpenAIAudioClient? _client;

    private static async Task<OpenAIAudioClient> EnsureClientAsync()
    {
        if (_initTask == null)
        {
            await InitLock.WaitAsync().ConfigureAwait(false);
            try { _initTask ??= InitCoreAsync(); }
            finally { InitLock.Release(); }
        }
        await _initTask.ConfigureAwait(false);
        return _client!;
    }

    private static async Task InitCoreAsync()
    {
        var sw = Stopwatch.StartNew();
        var config = new Configuration
        {
            AppName = "SideDesk",
            ModelCacheDir = ModelRoot,           // 预置模型目录（随包分发；实测文件系统扫描即判定 IsCached）
            DisableNonessentialTelemetry = true,
        };
        await FoundryLocalManager.CreateAsync(config, RuntimeLogLogger.Instance, null).ConfigureAwait(false);
        var catalog = await FoundryLocalManager.Instance.GetCatalogAsync(null).ConfigureAwait(false);
        var model = await catalog.GetModelAsync(ModelAlias, null).ConfigureAwait(false);
        if (model == null)
            throw new InvalidOperationException($"本地模型 {ModelAlias} 不可用（未随包就位或缓存未命中）");
        await model.LoadAsync().ConfigureAwait(false);
        var client = await model.GetAudioClientAsync(null).ConfigureAwait(false);
        client.Settings.Language = "zh"; // 必须：不设会触发 Whisper 翻译行为（实测输出英文）
        client.Settings.Temperature = 0; // 贪心解码：听写需确定性输出（默认采样导致同音频转写结果波动）
        _client = client;
        Framework.RuntimeLog.Info("Whisper", $"引擎就绪：模型 {model.Id} 初始化+加载 {sw.ElapsedMilliseconds}ms");
#pragma warning restore CS0618
    }

    // ---------- WAV 封装（16kHz/16bit/mono 裸 PCM → 44 字节头标准 wav） ----------

    internal static byte[] BuildWav(byte[] pcm)
    {
        const int sampleRate = 16000, channels = 1, bits = 16;
        int dataLen = pcm.Length;
        var wav = new byte[44 + dataLen];
        void W(int off, string s) { for (int i = 0; i < s.Length; i++) wav[off + i] = (byte)s[i]; }
        void U32(int off, uint v) { wav[off] = (byte)v; wav[off + 1] = (byte)(v >> 8); wav[off + 2] = (byte)(v >> 16); wav[off + 3] = (byte)(v >> 24); }
        void U16(int off, ushort v) { wav[off] = (byte)v; wav[off + 1] = (byte)(v >> 8); }
        W(0, "RIFF"); U32(4, (uint)(36 + dataLen)); W(8, "WAVE");
        W(12, "fmt "); U32(16, 16); U16(20, 1); U16(22, channels);
        U32(24, sampleRate); U32(28, (uint)(sampleRate * channels * bits / 8));
        U16(32, (ushort)(channels * bits / 8)); U16(34, bits);
        W(36, "data"); U32(40, (uint)dataLen);
        Buffer.BlockCopy(pcm, 0, wav, 44, dataLen);
        return wav;
    }

    public void Dispose()
    {
        _pumping = false;
        StopMic();
        _segmenter.SegmentReady -= EnqueueTranscription;
        // 静态 manager/model/client 为进程级共享（多窗口），不在单实例 Dispose 释放
    }
}
