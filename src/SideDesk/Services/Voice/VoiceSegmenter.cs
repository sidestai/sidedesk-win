namespace SideDesk.Services.Voice;

/// <summary>
/// 能量阈值语音分段器（issue #44，纯逻辑无 IO——单测友好）：
/// 吃 16kHz/16bit/单声道 PCM 块（任意切分），按帧（30ms）跟踪 RMS 能量，
/// 连续超阈若干帧判定语音开始（带回溯 pre-roll 保住句首），连续静音超时判定句尾，
/// 产出一整段语音 PCM 供批量转写（Whisper 非流式引擎按段转写）。
/// 实测依据：Foundry Local 2.0.1 的实时流 API 不可用（半成品，官方标注 real-time 为 planned），
/// 段级转写走已验证的 TranscribeAudioAsync 路径，句粒度与 SAPI 既有 UX 对齐。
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

    private readonly object _lock = new();
    private readonly byte[] _carry = new byte[FrameBytes]; // 帧残余字节（任意块长切分）
    private int _carryLen;
    private readonly Queue<byte[]> _preRoll = new();       // 最近若干帧（语音开始前回溯）
    private readonly List<byte[]> _segment = new();        // 当前累积语音帧
    private int _aboveRun, _belowRun;
    private bool _inSpeech;
    private double _noiseFloor = 500.0;                    // 自适应噪声底（慢升快降）

    /// <summary>产出完整语音段（16kHz/16bit/单声道裸 PCM）；在 Feed/Flush 的调用线程上触发</summary>
    public event Action<byte[]>? SegmentReady;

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
        }
    }

    private void ProcessFrame(byte[] frame)
    {
        double rms = ComputeRms(frame);
        try { FrameEnergy?.Invoke(rms / 32768.0); } catch { } // UI 消费异常不阻断分段（#84）
        double threshold = Math.Max(_noiseFloor * 3.0, AbsoluteFloor);

        if (rms > threshold)
        {
            _aboveRun++;
            _belowRun = 0;
        }
        else
        {
            _belowRun++;
            _aboveRun = 0;
            // 噪声底自适应：语音外才更新（慢升快降：跟随环境缓慢变吵，安静立刻反映）
            _noiseFloor = rms < _noiseFloor ? _noiseFloor * 0.9 + rms * 0.1 : Math.Min(_noiseFloor * 1.001, 5000);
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
                foreach (var f in _preRoll) _segment.Add(f);
                _preRoll.Clear();
                _belowRun = 0;
            }
            return;
        }

        // 语音中：累积当前帧
        _segment.Add((byte[])frame.Clone());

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
    }

    private void EmitSegment(int? frameCount = null)
    {
        int n = frameCount ?? _segment.Count;
        var bytes = new byte[n * FrameBytes];
        int off = 0;
        for (int i = 0; i < n; i++) { Buffer.BlockCopy(_segment[i], 0, bytes, off, FrameBytes); off += FrameBytes; }
        SegmentReady?.Invoke(bytes);
    }

    private void ResetSpeech()
    {
        _inSpeech = false;
        _segment.Clear();
        _aboveRun = _belowRun = 0;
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
