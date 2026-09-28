using System;
using System.IO;
using System.Threading;
using NAudio.Wave;

namespace SideDesk.Services.Voice;

/// <summary>
/// 语音前端管线（ADR-0016）：**采集 + 前处理的唯一实现**。
///
/// 本类之前，<see cref="SenseVoiceRecognizer"/> 与 <see cref="WhisperVoiceRecognizer"/> 各自
/// 手抄了同一套接线：`WaveInEvent` 初始化块、`DataAvailable` 里的三连处理、流泵、
/// `StopMic`、失败路径、以及 4 遍 `Reset()` 序列（其中一遍顺序还不一样）。
/// 四份拷贝里只有一份带会话留档 —— 于是切到 Whisper 档，留档能力**静默消失**。
///
/// 链序**逐字对齐**原 <c>SenseVoiceRecognizer.StartMic</c> 的回调（含"先留档原始"的理由）：
/// <code>
/// 留档原始 → 降噪（用上一帧 VAD 判决）→ 增益归一化 → 分段（VAD 在分段器内部）
/// </code>
///
/// 全量护栏测试（<c>VoiceSegmenterTests</c> / <c>SpectralBandsTests</c> /
/// <c>MicGainNormalizerTests</c> / <c>SpeechVadTests</c> 等六组）一字不改即为回归证明。
/// </summary>
public sealed class VoiceFrontEnd : IDisposable
{
    private readonly string _logTag;
    private readonly string _pumpName;
    private readonly SpeechVad? _vad;
    private readonly MicGainNormalizer _gain = new();
    private readonly SpeechNoiseSuppressor _ns = new();

    private IAudioSource? _source;
    private VoiceSessionRecorder? _capture;
    private Thread? _streamPump;

    /// <param name="logTag">日志分类标签（"SenseVoice" / "Whisper"）</param>
    /// <param name="vad">语音活动检测；null 时分段器走纯能量判据（老路径，逐字节不变）</param>
    /// <param name="pumpName">流泵线程名；缺省 <c>{logTag}StreamPump</c></param>
    public VoiceFrontEnd(string logTag, SpeechVad? vad = null, string? pumpName = null)
    {
        _logTag = logTag;
        _pumpName = pumpName ?? (logTag + "StreamPump");
        _vad = vad;
        Segmenter = new VoiceSegmenter(vad);
    }

    /// <summary>分段器：引擎订阅它的事件（SegmentReady / SpeechStarted / SpeechFrame / …）</summary>
    public VoiceSegmenter Segmenter { get; }

    /// <summary>VAD 实例（未传则为 null）；供测试观察收敛状态</summary>
    public SpeechVad? Vad => _vad;

    /// <summary>本会话的留档器；只在 <c>SIDESK_VOICE_CAPTURE_DIR</c> 设置时非 null</summary>
    public VoiceSessionRecorder? Capture => _capture;

    // ---------- 会话生命周期 ----------

    /// <summary>
    /// 复位全部前端状态。**整库唯一的 <see cref="VoiceSegmenter.Reset"/> 调用点。**
    /// <para>
    /// 第三行 <c>_vad?.Reset()</c> 是**冗余但有意为之**的：<see cref="VoiceSegmenter.Reset"/>
    /// 内部本来就会调它，但把这条不变量挂在另一个类的私有实现上是脆的。
    /// <see cref="SpeechVad.Reset"/> 只清收敛计数/挂起/本帧判决、**保留已学噪声底**，因此幂等。
    /// </para>
    /// </summary>
    public void Reset()
    {
        _gain.Reset();          // 重新起算电平估计：麦克风可能换了/音量可能被调过
        _ns.Reset();            // 降噪增益回到透明（噪声底保留）
        _vad?.Reset();          // 见上方说明：显式，不依赖分段器内部那一次
        Segmenter.Reset();
    }

    /// <summary>开始识别本地麦克风。失败时已释放设备并抛 <see cref="InvalidOperationException"/>。</summary>
    public void StartMic()
    {
        try
        {
            var src = new MicAudioSource();
            _capture = VoiceSessionRecorder.TryStart(VoiceFormat.SampleRate, VoiceFormat.Channels, VoiceFormat.BytesPerSample * 8);
            _source = src;
            src.Start(OnBlock);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn(_logTag, $"麦克风启动失败: {ex.Message}");
            StopCapturing();
            throw new InvalidOperationException("麦克风启动失败：" + ex.Message, ex);
        }
    }

    /// <summary>开始识别外部 PCM 流。调用方承诺它是规范格式。</summary>
    public void StartStream(Stream pcm)
    {
        var src = new StreamAudioSource(pcm, _logTag, _pumpName);
        _source = src;
        _streamPump = src.Pump;
        src.Start(OnBlock);
    }

    /// <summary>
    /// 停止采集并冲刷在途语音段。
    /// <para>
    /// **顺序不可换**：先停源，再等流泵自然排空（流 Complete 后 Read 返回 0 自行退出），
    /// 立刻切断会丢掉尾部音频（手机路径实测复现过）；最后才冲刷分段器。
    /// </para>
    /// </summary>
    /// <param name="flush">
    /// 是否冲刷在途语音段。**正收尾路径传 true**；<see cref="Dispose"/> 传 false ——
    /// 释放路径上冲刷会触发 <c>SegmentReady</c>，而调用方（异常/切引擎）并没有等着收文本，
    /// 那是一次行为变化。
    /// </param>
    public void StopCapturing(bool flush = true)
    {
        var src = _source;
        _source = null;
        var pump = Interlocked.Exchange(ref _streamPump, null);
        src?.Stop();

        if (pump != null && pump.IsAlive)
        {
            try { pump.Join(3000); } catch { }
        }

        if (!flush) return;
        try { Segmenter.Flush(); }
        catch (Exception ex) { Framework.RuntimeLog.Debug(_logTag, $"冲刷失败: {ex.Message}"); }
    }

    /// <summary>
    /// 用**最终定稿文本**收尾会话录音并落盘。
    /// 由引擎在 <c>Seal()</c> 之后调用 —— 文本要到那时才定稿，同源留档才能直接拿去做 CER。
    /// </summary>
    public void FinishCapture(string finalText)
    {
        var capture = Interlocked.Exchange(ref _capture, null);
        if (capture == null) return;
        capture.Finish(finalText);
        capture.Dispose();
    }

    public void Dispose()
    {
        StopCapturing(flush: false);   // 释放路径不冲刷：那会触发 SegmentReady，而没人等着收文本
        // 未走 StopAsync 就释放（异常/切引擎）时，仍把已录到的音频收成可读文件
        var capture = Interlocked.Exchange(ref _capture, null);
        capture?.Dispose();
    }

    // ---------- 唯一的处理链 ----------

    private void OnBlock(byte[] buffer, int offset, int count)
    {
        // 顺序有讲究：① 先留档**原始**音频（语料要的是麦克风原样，微信那侧也是这个信号）；
        // ② 再降噪；③ 再归一化；④ 最后喂分段器。
        // 反过来会把放大后的音频写进语料，之后无法还原真实电平。
        _capture?.Append(buffer, offset, count);
        // ② 降噪用**上一帧**的 VAD 判决更新噪声估计——降噪在 VAD 上游，这是标准的一帧闭环
        _ns.Process(buffer, offset, count, _vad?.IsSpeechLastFrame ?? false);
        _gain.Process(buffer, offset, count);
        Segmenter.Feed(buffer, offset, count);
    }
}

/// <summary>麦克风采集源：包 <see cref="WaveInEvent"/>。回调和释放都在 NAudio 的线程语义下。</summary>
internal sealed class MicAudioSource : IAudioSource
{
    private WaveInEvent? _waveIn;

    public AudioFormatInfo Format => VoiceFormat.Canonical;

    public void Start(AudioBlockHandler onBlock)
    {
        var w = new WaveInEvent
        {
            // 直接向设备请求规范格式：驱动/WinMM 负责转换，本侧不需要重采样
            WaveFormat = new WaveFormat(VoiceFormat.SampleRate, VoiceFormat.BytesPerSample * 8, VoiceFormat.Channels),
            BufferMilliseconds = 100,
            NumberOfBuffers = 4,
        };
        w.DataAvailable += (_, e) => onBlock(e.Buffer, 0, e.BytesRecorded);
        _waveIn = w;
        w.StartRecording();
    }

    public void Stop()
    {
        var w = _waveIn;
        _waveIn = null;
        if (w == null) return;
        try { w.StopRecording(); } catch { }
        try { w.Dispose(); } catch { }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// 外部 PCM 流采集源：后台线程按 100ms 块泵出。
/// <para>
/// **不做格式校验之外的重采样** —— 调用方承诺送来的是规范格式。
/// 校验由 <see cref="VoiceFrontEnd"/> 侧的契约保证（本轮先落类型，Phase 2 加运行期校验）。
/// </para>
/// </summary>
internal sealed class StreamAudioSource : IAudioSource
{
    private readonly Stream _pcm;
    private readonly string _logTag;
    private readonly string _pumpName;
    private volatile bool _pumping;

    public StreamAudioSource(Stream pcm, string logTag, string pumpName)
    {
        _pcm = pcm;
        _logTag = logTag;
        _pumpName = pumpName;
    }

    public AudioFormatInfo Format => VoiceFormat.Canonical;

    /// <summary>泵线程句柄（<see cref="VoiceFrontEnd.StopCapturing"/> 要先等它排空）</summary>
    public Thread? Pump { get; private set; }

    public void Start(AudioBlockHandler onBlock)
    {
        _pumping = true;
        var t = new Thread(() =>
        {
            var buf = new byte[VoiceFormat.Canonical.FrameBytes(100)];   // 100ms
            try
            {
                while (_pumping)
                {
                    int n = _pcm.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    onBlock(buf, 0, n);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug(_logTag, $"远程流泵结束: {ex.Message}");
            }
        })
        { IsBackground = true, Name = _pumpName };
        Pump = t;
        t.Start();
    }

    public void Stop() => _pumping = false;

    public void Dispose() => Stop();
}
