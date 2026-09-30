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
            AttachSource(src);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn(_logTag, $"麦克风启动失败: {ex.Message}");
            StopCapturing();
            throw new InvalidOperationException("麦克风启动失败：" + ex.Message, ex);
        }
    }

    /// <summary>
    /// 开始识别外部 PCM 流。
    /// <para>
    /// <paramref name="from"/> 是**调用方对自己送来那份音频的声明**：
    /// 传了就按它转换到规范格式（<see cref="PcmFormatConverter.ToCanonical"/>），
    /// 不传则按规范格式处理（零成本直通，与迁移前行为一致）。
    /// </para>
    /// <para>
    /// ⚠️ **已知缺口**：不传时"假设送来的是 16k"这件事**无法校验** ——
    /// <c>IVoiceRecognizer.StartStream(Stream)</c> 的签名里没有格式参数，
    /// 而那个接口在 ADR-0016 里被刻意冻结。所以手机中继哪天真送来 48k 而调用方不声明，
    /// 仍然会静默识别成乱码。**要堵这个缺口必须扩接口**，那是接在线档时的事。
    /// </para>
    /// </summary>
    public void StartStream(Stream pcm, AudioFormatInfo? from = null)
    {
        var src = new StreamAudioSource(pcm, _logTag, _pumpName, from);
        _streamPump = src.Pump;   // 泵线程在构造期已建好，这里不可能为 null
        AttachSource(src);
    }

    /// <summary>
    /// 挂上一个采集源。**格式契约的类型级落点**（ADR-0016 分层图里 L0 那一行）：
    /// 源必须产出规范格式，否则管线后面每一环都错标了 —— 降噪的频带划分、
    /// 分段器的帧长、模型的输入采样率。两个内置源都硬编码 Canonical，
    /// 这条断言实际是给未来的 <c>WasapiAudioSource</c> / <c>OpusAudioSource</c> 立的规矩
    /// （WASAPI 端点给 48k/2ch/float32，转换必须发生在源内部）。
    /// </summary>
    private void AttachSource(IAudioSource src)
    {
        if (!src.Format.IsCanonical)
            throw new NotSupportedException(
                $"音频源 {src.GetType().Name} 产出非规范格式 {src.Format}；ADR-0016 要求 {VoiceFormat.Canonical}");
        _source = src;
        src.Start(OnBlock);
    }

    /// <summary>
    /// 停止采集并冲刷在途语音段。
    /// <para>
    /// **顺序不可换**：先**等流泵把流读到自然结束**（有限流 Read 返回 0 自行退出），
    /// 再 <see cref="IAudioSource.Stop"/> 兜底切断，最后才冲刷分段器。
    /// </para>
    /// <para>
    /// ⚠️ **这里曾经是反的，症状比"丢尾部"严重得多**：先 <c>Stop()</c> 会把 <c>_pumping</c>
    /// 置 false，而泵线程若**还没跑到 <c>while (_pumping)</c> 那一行**，就等于从未读过任何数据 ——
    /// <c>StartStream(有限流)</c> 之后立刻 <c>StopCapturing()</c> 会让**整段音频凭空消失**。
    /// 现场离症状很远：集成测试里表现为"12 秒音频、会话墙钟 0.00 秒"。
    /// 由 <c>VoiceFrontEndTests.立刻停止_泵仍须把流读完</c> 守着（该测试**不 Sleep**，
    /// 而既有那条靠 <c>Sleep(200)</c> 恰好掩盖了这个窗口）。
    /// </para>
    /// <para>
    /// <c>Join(3000)</c> 是有界的：实时中继那种不会自然结束的流最多等 3 秒，
    /// 随后仍由 <c>Stop()</c> 强制切断。麦克风路径不走这里（<c>_streamPump</c> 为 null，立即停设备）。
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

        // ① 先让泵把流读完（自然结束）—— 顺序反了会丢掉**全部**在途音频，见上方告示
        if (pump != null && pump.IsAlive)
        {
            try { pump.Join(3000); } catch { }
        }
        // ② 兜底切断：流不结束（实时中继）或 3 秒内没退出的场合
        src?.Stop();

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
/// 外部 PCM 流采集源：后台线程按 100ms 块泵出，**产出一律是规范格式**。
/// <para>
/// 调用方可以声明自己送来的是什么格式（<paramref name="from"/>）：非规范时逐块转换
/// （<see cref="PcmFormatConverter"/>）；不声明则按规范格式直通 —— 零拷贝、与迁移前行为一致。
/// </para>
/// <para>
/// **泵线程在构造期就建好**，因此 <see cref="Pump"/> 从实例存在起即非 null，
/// 调用方不必依赖"先 Start 再读 Pump"这种隐式顺序 —— 依赖过，并因此丢过尾部音频
/// （见 ADR-0016 不变量 5）。
/// </para>
/// </summary>
internal sealed class StreamAudioSource : IAudioSource
{
    private readonly Stream _pcm;
    private readonly string _logTag;
    private readonly AudioFormatInfo? _from;
    private volatile bool _pumping;
    private AudioBlockHandler? _onBlock;

    public StreamAudioSource(Stream pcm, string logTag, string pumpName, AudioFormatInfo? from = null)
    {
        _pcm = pcm;
        _logTag = logTag;
        _from = from;
        Pump = new Thread(PumpLoop) { IsBackground = true, Name = pumpName };
    }

    public AudioFormatInfo Format => VoiceFormat.Canonical;

    /// <summary>泵线程句柄（<see cref="VoiceFrontEnd.StopCapturing"/> 要先等它排空）</summary>
    public Thread Pump { get; }

    public void Start(AudioBlockHandler onBlock)
    {
        _onBlock = onBlock ?? throw new ArgumentNullException(nameof(onBlock));
        _pumping = true;
        Pump.Start();
    }

    private void PumpLoop()
    {
        var onBlock = _onBlock!;
        // 输入块按声明格式的 100ms 计；不声明时就是规范格式的 100ms（3200 字节）
        var fmt = _from ?? VoiceFormat.Canonical;
        var buf = new byte[fmt.FrameBytes(100)];
        bool needConvert = !fmt.IsCanonical;
        try
        {
            while (_pumping)
            {
                int n = _pcm.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                if (needConvert)
                {
                    // 转换在泵线程上、不在音频回调线程上 —— 分配是安全的
                    var converted = PcmFormatConverter.ToCanonical(buf, 0, n, fmt);
                    if (converted.Length > 0) onBlock(converted, 0, converted.Length);
                }
                else
                {
                    onBlock(buf, 0, n);
                }
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug(_logTag, $"远程流泵结束: {ex.Message}");
        }
    }

    public void Stop() => _pumping = false;

    public void Dispose() => Stop();
}
