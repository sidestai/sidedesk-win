namespace SideDesk.Services.Voice;

/// <summary>
/// 能量阈值语音分段器（issue #44，纯逻辑无 IO——单测友好）：
/// 吃 16kHz/16bit/单声道 PCM 块（任意切分），按帧（30ms）跟踪 RMS 能量，
/// 连续超阈若干帧判定语音开始（带回溯 pre-roll 保住句首），连续静音超时判定句尾，
/// 产出一整段语音 PCM 供批量转写（Whisper 非流式引擎按段转写）。
/// 实测依据：Foundry Local 2.0.1 的实时流 API 不可用（半成品，官方标注 real-time 为 planned），
/// 段级转写走已验证的 TranscribeAudioAsync 路径，句粒度与 SAPI 既有 UX 对齐。
///
/// 流式扩展（微信化，见 ADR-0014）：在不改变既有 SegmentReady 语义的前提下，额外上抛
/// SpeechStarted / SpeechFrame / ProvisionalSegmentReady —— 供上层做段内滑动窗口重解码。
/// 既有分段判据与产出**一字未改**，VoiceSegmenterTests 是回归保护。
///
/// 前端扩展（见 ADR-0015）：构造函数可选传入 <see cref="SpeechVad"/>。传了且它已收敛时，
/// "是不是语音"由 VAD 判决；未收敛（含没传）时一律回落到原来的能量判据。
/// 默认无参构造的行为与加 VAD 之前**逐字节一致**。
/// </summary>
public sealed class VoiceSegmenter
{
    // ---- 参数（16kHz/16bit/mono：1 帧 = 30ms = 960 字节 = 480 样本）----
    /// <summary>帧能量（RMS / 32768 → [0,1]）：供按钮声波动画等 UI 消费（#84）</summary>
    public event Action<double>? FrameEnergy;

    /// <summary>帧长（毫秒）</summary>
    public const int FrameMs = 30;
    /// <summary>每帧字节数（16000 * 2 * 30 / 1000）</summary>
    public const int FrameBytes = 16000 * 2 * FrameMs / 1000;

    private const int SpeechStartFrames = 4;    // 连续超阈 120ms → 语音开始
    private const int SilenceEndFrames = 20;    // 连续静音 600ms → 句尾
    private const int MinSegmentFrames = 10;    // 短于 300ms 的段丢弃（噪声爆破）
    private const int MaxSegmentFrames = 500;   // 15s 强制切段（连续说话不停顿时不无限累积）
    private const int PreRollFrames = 7;        // 回溯 210ms 保住句首辅音
    private const double AbsoluteFloor = 250.0; // 绝对能量下限（安静房间噪声底兜底）

    // ---- 流式扩展参数（ADR-0014；只影响新事件，不影响既有产出）----
    /// <summary>段内临时边界的判据：连续静音 240ms（比句尾的 600ms 短，用来尽早定稿一块）</summary>
    private const int ProvisionalSilenceFrames = 8;
    /// <summary>段内切块的最小时长：1.5s（更短没有意义，且会让重解码窗口过碎）</summary>
    private const int ProvisionalMinFrames = 50;
    /// <summary>临时块之间的音频重叠 300ms —— 防止边界恰好切在字中间导致两半都识别错</summary>
    private const int ProvisionalOverlapFrames = 10;

    private readonly object _lock = new();
    private readonly byte[] _carry = new byte[FrameBytes]; // 帧残余字节（任意块长切分）
    private int _carryLen;
    private readonly Queue<byte[]> _preRoll = new();       // 最近若干帧（语音开始前回溯）
    private readonly List<byte[]> _segment = new();        // 当前累积语音帧
    private int _aboveRun, _belowRun;
    private bool _inSpeech;
    private double _noiseFloor = 500.0;                    // 自适应噪声底（慢升快降）
    private int _lastBoundaryFrame;                        // 段内上次临时边界的帧号
    private readonly SpeechVad? _vad;                      // 可选 VAD（ADR-0015）；null = 纯能量判据

    /// <param name="vad">
    /// 语音活动检测。**为 null 时本类的行为与 ADR-0015 之前逐字节一致**——既有单测全部构造
    /// 无参实例，因此它们同时是"新代码没有改动老路径"的回归证明。
    /// </param>
    public VoiceSegmenter(SpeechVad? vad = null)
    {
        _vad = vad;
    }

    /// <summary>产出完整语音段（16kHz/16bit/单声道裸 PCM）；在 Feed/Flush 的调用线程上触发</summary>
    public event Action<byte[]>? SegmentReady;

    // ---- 流式事件（ADR-0014）：均在 Feed/Flush 的调用线程、_lock 内触发 ----
    // 与 SegmentReady 同一个纪律：**处理器必须廉价**（只入队/追加，禁止解码），否则会拖住音频线程。

    /// <summary>语音起点（pre-roll 回溯完成、判定进入语音后触发一次）</summary>
    public event Action? SpeechStarted;

    /// <summary>
    /// 语音进行中逐帧上抛（每帧一个数组，所有权移交接收方——处理器可长期持有）。
    /// 注意：传的是新分配的 clone，不是内部复用的 _carry，接收方无需再拷。
    /// </summary>
    public event Action<byte[]>? SpeechFrame;

    /// <summary>
    /// 段内临时边界（连续静音 240ms 且本段已达 1.5s）：上抛「自上次边界以来 + 300ms 重叠」的音频。
    /// **不改变分段状态**——最终 SegmentReady 仍覆盖整个段（既有语义与测试完全不变）。
    /// </summary>
    public event Action<byte[]>? ProvisionalSegmentReady;

    /// <summary>喂入任意长度的 PCM 块（线程安全）</summary>
    public void Feed(byte[] pcm, int offset, int count)
    {
        lock (_lock)
        {
            int pos = offset;
            int end = offset + count;
            // 先拼满 carry 成一帧
            while (pos < end)
            {
                int need = FrameBytes - _carryLen;
                int take = Math.Min(need, end - pos);
                Buffer.BlockCopy(pcm, pos, _carry, _carryLen, take);
                _carryLen += take;
                pos += take;
                if (_carryLen == FrameBytes)
                {
                    ProcessFrame(_carry);
                    _carryLen = 0;
                }
            }
        }
    }

    /// <summary>停止时冲刷：在途语音段（≥ 最短时长）立即产出；返回是否有产出</summary>
    public bool Flush()
    {
        lock (_lock)
        {
            bool emitted = false;
            if (_inSpeech && _segment.Count >= MinSegmentFrames)
            {
                EmitSegment(); // 在锁内触发事件：调用方（转写链）需异步外抛，不得在事件里做重活
                emitted = true;
            }
            ResetSpeech();
            _carryLen = 0;
            return emitted;
        }
    }

    /// <summary>重置全部状态（会话边界）</summary>
    public void Reset()
    {
        lock (_lock)
        {
            ResetSpeech();
            _preRoll.Clear();
            _carryLen = 0;
            _aboveRun = _belowRun = 0;
            _vad?.Reset();   // 新会话要重新观察背景才有权接管判决（噪声底本身保留）
        }
    }

    private void ProcessFrame(byte[] frame)
    {
        double rms = ComputeRms(frame);
        try { FrameEnergy?.Invoke(rms / 32768.0); } catch { } // UI 消费异常不阻断分段（#84）
        double threshold = Math.Max(_noiseFloor * 3.0, AbsoluteFloor);
        bool energySaysSpeech = rms > threshold;

        // 能量域噪声底：只在能量判为非语音时更新。它服务于下面的能量兜底路径，
        // 与 VAD 的逐带噪声底互不干扰（慢升快降：跟随环境缓慢变吵，安静立刻反映）
        if (!energySaysSpeech)
            _noiseFloor = rms < _noiseFloor ? _noiseFloor * 0.9 + rms * 0.1 : Math.Min(_noiseFloor * 1.001, 5000);

        // VAD 每帧都要喂——它必须观察帧才能建立噪声底。但只有**收敛后**才有权改判决；
        // 收敛前一律用能量判据。（ADR-0015）
        //
        // 另外加一条**强能量否决**作为安全网：VAD 主导有一个灾难性失效模式——它的噪声底在会话
        // 开头可能学错（例如一开口就是连续说话，把语音学成了背景），此后它会对真语音说"非语音"，
        // 于是一个段都产不出来。要求"强能量"（两倍阈值）才否决，是为了不影响它在噪声环境下的主业：
        // 稳态噪声通常到不了两倍阈值，VAD 仍说了算。
        bool vadSaysSpeech = _vad != null && _vad.IsSpeech(frame, 0, frame.Length);
        bool strongEnergy = rms > Math.Max(_noiseFloor * 6.0, AbsoluteFloor * 2.0);
        bool isSpeech = _vad is { Enabled: true, IsConverged: true }
            ? (vadSaysSpeech || strongEnergy)
            : energySaysSpeech;

        if (isSpeech)
        {
            _aboveRun++;
            _belowRun = 0;
        }
        else
        {
            _belowRun++;
            _aboveRun = 0;
        }

        if (!_inSpeech)
        {
            // 维护回溯环（语音开始后前几帧也要）
            _preRoll.Enqueue((byte[])frame.Clone());
            while (_preRoll.Count > PreRollFrames) _preRoll.Dequeue();

            if (_aboveRun >= SpeechStartFrames)
            {
                _inSpeech = true;
                // 回溯带走 pre-roll（含语音起点前 210ms），保住句首
                foreach (var f in _preRoll)
                {
                    _segment.Add(f);
                    // 流式扩展：pre-roll 帧也要逐帧上抛——否则滑动窗口会比整段少掉开头这 210ms，
                    // 段首辅音在中间结果里会缺失（整段 SegmentReady 不受影响，它直接读 _segment）。
                    try { SpeechFrame?.Invoke(f); } catch { }
                }
                _preRoll.Clear();
                _belowRun = 0;
                _lastBoundaryFrame = 0;
                // 流式扩展：通知上层开始一个语音段（处理器只应重置窗口状态）
                try { SpeechStarted?.Invoke(); } catch { }
            }
            return;
        }

        // 语音中：累积当前帧
        // 注意：这里的 clone 同时供内部 _segment 与 SpeechFrame 使用——**不得**改回传 frame 本身，
        // frame 就是由 Feed 复用的 _carry 缓冲，下一秒就会被覆写（别名陷阱）。
        var copy = (byte[])frame.Clone();
        _segment.Add(copy);
        try { SpeechFrame?.Invoke(copy); } catch { }

        if (_belowRun >= SilenceEndFrames)
        {
            // 句尾：裁剪尾部静音帧再发出（静音已按帧累积用于判尾，但不应进入转写——
            // 减少解码耗时段长、避免尾部 0.6s 空白）
            int keep = _segment.Count - _belowRun;
            if (keep >= MinSegmentFrames) EmitSegment(keep);
            ResetSpeech();
        }
        else if (_segment.Count >= MaxSegmentFrames)
        {
            // 连续说话超上限：强制切段并立即开始新段（不丢后续内容）
            EmitSegment();
            ResetSpeech();
        }
        else if (_belowRun == ProvisionalSilenceFrames && _segment.Count >= ProvisionalMinFrames)
        {
            // 流式扩展：段内临时边界（用 == 保证一次静音run只触发一次）。
            // 只上抛音频快照，**不动分段状态**——最终 SegmentReady 仍覆盖整段。
            int endFrame = _segment.Count - _belowRun;          // 裁掉当前静音
            int startFrame = Math.Max(0, _lastBoundaryFrame - ProvisionalOverlapFrames);
            if (endFrame > startFrame)
            {
                EmitRange(startFrame, endFrame, ProvisionalSegmentReady);
                _lastBoundaryFrame = endFrame;
            }
        }
    }

    private void EmitSegment(int? frameCount = null)
    {
        int n = frameCount ?? _segment.Count;
        EmitRange(0, n, SegmentReady);
    }

    /// <summary>把 _segment 的 [start, end) 帧拼成裸 PCM 并交给 sink（既有 EmitSegment 与流式边界共用）。</summary>
    private void EmitRange(int start, int end, Action<byte[]>? sink)
    {
        if (sink == null || end <= start) return;
        int n = end - start;
        var bytes = new byte[n * FrameBytes];
        int off = 0;
        for (int i = start; i < end; i++) { Buffer.BlockCopy(_segment[i], 0, bytes, off, FrameBytes); off += FrameBytes; }
        sink(bytes);
    }

    private void ResetSpeech()
    {
        _inSpeech = false;
        _segment.Clear();
        _aboveRun = _belowRun = 0;
        _lastBoundaryFrame = 0;
    }

    /// <summary>帧 RMS（16bit 小端样本）</summary>
    internal static double ComputeRms(byte[] frame)
    {
        int n = frame.Length / 2;
        if (n == 0) return 0;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            short s = (short)(frame[i * 2] | (frame[i * 2 + 1] << 8));
            sum += (double)s * s;
        }
        return Math.Sqrt(sum / n);
    }
}
