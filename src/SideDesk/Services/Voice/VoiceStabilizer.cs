namespace SideDesk.Services.Voice;

/// <summary>
/// 流式会话文本的水位线状态机（ADR-0014）：把"临时块 / 整段权威 / 窗口部分结果"三种来源
/// 归并成单调演进的 <see cref="VoiceTranscript"/>。
///
/// <para><b>三个缓冲</b>：</para>
/// <list type="bullet">
/// <item><c>_sessionText</c>：既往已定稿的段（只追加，永不改写）</item>
/// <item><c>_segmentChunks</c>：本段的临时块（由 <see cref="CommitChunk"/> 逐块去重叠累积）</item>
/// <item><c>_window</c>：本段最后一次临时边界之后的未定稿尾部（由 <see cref="ApplyPartial"/> 整体替换）</item>
/// </list>
/// <para><c>Text = _sessionText + _segmentChunks + _window</c>。</para>
///
/// <para><b>两条水位线</b>：<c>SealedLength = _sessionText.Length</c>（**真正不可变**的部分，
/// 只增不减）；<c>CommittedLength = (_sessionText + _segmentChunks).Length</c>（**已定稿可注入**，
/// 但 <see cref="SealSegment"/> 会在段末用整段权威结果整体替换本段累积 —— 文本变短时这个数
/// 会**回退**，实测出现过 21 → 18）。契约与有界性写在 <see cref="VoiceTranscript"/> 上。</para>
///
/// <para><b>为什么整段权威要"替换"而不是"追加"</b>：段内临时块是按能量谷切的，边界可能落在词中间；
/// 段结束时引擎给的是**整段**的权威转写，它与临时块的切分不一致，只能整体替换本段的累积，
/// 否则会出现重复或错位的半句。对照腾讯云实时 ASR：那边的 <c>sentence_type</c> 由服务端保证一致，
/// 本地引擎没有这个保证，所以必须靠"段末替换"兜底。</para>
///
/// <para>纯逻辑、无 IO、无锁（调用方保证串行）——单测友好。</para>
/// </summary>
public sealed class VoiceStabilizer
{
    private readonly int _maxOverlapChars;
    private readonly int _minOverlapChars;

    private string _sessionText = "";
    private string _segmentChunks = "";
    private string _window = "";

    private int _appliedWindowRevision;
    private int _revision;

    /// <param name="minOverlapChars">去重叠时最少要匹配几个字才认定是重复（太小会误吃正文）</param>
    /// <param name="maxOverlapChars">去重叠的最长匹配长度上限</param>
    public VoiceStabilizer(int minOverlapChars = 2, int maxOverlapChars = 8)
    {
        _minOverlapChars = Math.Max(1, minOverlapChars);
        _maxOverlapChars = Math.Max(_minOverlapChars, maxOverlapChars);
    }

    /// <summary>当前快照（UI 与注入的唯一读口）</summary>
    public VoiceTranscript Current => new(_sessionText + _segmentChunks + _window,
        (_sessionText + _segmentChunks).Length, _revision, _sessionText.Length);

    /// <summary>
    /// 临时边界块到达：与已累积文本做「尾-首去重叠」后追加，水位线前移。
    /// 返回是否真的改变了文本。
    /// </summary>
    public bool CommitChunk(string chunkText)
    {
        if (string.IsNullOrEmpty(chunkText)) return false;
        var body = StripOverlap(_segmentChunks, chunkText);
        if (body.Length == 0) return false;   // 整块都是重叠（同一段音频的重复解码）——不记空账
        _segmentChunks += body;
        _revision++;
        return true;
    }

    /// <summary>
    /// 段定稿整段文本到达（权威）：整体替换本段的累积（临时块 + 窗口），并入既往文本。
    /// 这样段内的切分误差被一次性抹平。返回是否改变了文本。
    /// </summary>
    public bool SealSegment(string fullSegmentText)
    {
        fullSegmentText ??= "";
        bool changed = _segmentChunks.Length > 0 || _window.Length > 0
                       || fullSegmentText.Length > 0;
        _sessionText += fullSegmentText;
        _segmentChunks = "";
        _window = "";
        _appliedWindowRevision = 0;
        if (changed) _revision++;
        return changed;
    }

    /// <summary>
    /// 窗口部分结果：整体替换未定稿尾部。<paramref name="revision"/> 不大于已应用值则丢弃
    /// （慢到的旧解码结果不能回改新文本）。返回是否应用。
    /// </summary>
    public bool ApplyPartial(string windowText, int revision)
    {
        if (revision <= _appliedWindowRevision) return false;
        windowText ??= "";
        _appliedWindowRevision = revision;
        if (_window == windowText) return false;
        _window = windowText;
        _revision++;
        return true;
    }

    /// <summary>
    /// 会话结束：把未定稿尾部并入定稿（此后不再修订）。
    ///
    /// <para><b>无论尾部是否为空都推进 revision</b>：本方法产出的是一帧**将要发布的终态快照**，
    /// 而消费端（<see cref="Controls.VoiceSessionBuffer"/>）按"revision 不大于已见值即丢弃"来防乱序。
    /// 若尾部恰好为空就不推进，这一帧的 revision 会与上一帧相同而被丢弃——尾部非空时文本已经变了，
    /// 丢的就是**尾句**。所以 revision 的语义是"发布序号"，不是"内容变更计数"。</para>
    /// </summary>
    public VoiceTranscript Seal()
    {
        if (_window.Length > 0)
        {
            _segmentChunks += StripOverlap(_segmentChunks, _window);
            _window = "";
        }
        _revision++;
        return Current;
    }

    /// <summary>会话边界：清空全部状态（含版本号）。</summary>
    public void Reset()
    {
        _sessionText = "";
        _segmentChunks = "";
        _window = "";
        _appliedWindowRevision = 0;
        _revision = 0;
    }

    /// <summary>
    /// 尾-首去重叠：若 <paramref name="chunk"/> 的开头与 <paramref name="acc"/> 的结尾重复
    /// （临时块之间带 300ms 音频重叠，转写结果因此会有重复尾巴），返回去掉重复后的剩余部分。
    /// 没有足够长的重叠则原样返回。
    /// </summary>
    private string StripOverlap(string acc, string chunk)
    {
        if (acc.Length == 0 || chunk.Length == 0) return chunk;
        int limit = Math.Min(Math.Min(acc.Length, chunk.Length), _maxOverlapChars);
        for (int n = limit; n >= _minOverlapChars; n--)
        {
            if (string.CompareOrdinal(acc, acc.Length - n, chunk, 0, n) == 0)
                return chunk.Substring(n);
        }
        return chunk;
    }
}
