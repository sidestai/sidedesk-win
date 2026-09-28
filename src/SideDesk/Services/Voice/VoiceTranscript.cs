namespace SideDesk.Services.Voice;

/// <summary>
/// 流式会话文本快照（ADR-0014）。
///
/// <para><b>CommittedLength 是"稳定前缀水位线"</b>：[0, CommittedLength) 的字符已定稿、不会再变，
/// 可安全注入目标应用或落库；其后为未定稿尾部，下一次快照可能整体改写。</para>
///
/// <para><b>Revision 单调递增</b>：用于让消费端丢弃乱序/陈旧结果（例如慢到的部分解码结果）。
/// 因果对照腾讯云实时 ASR 的 <c>sentence_id</c> 与 <c>sentence_type</c>（0=不确定 / 1=确定）：
/// 本结构把「确定/不确定」表达成一条水位线，而非逐句状态位——因为本地引擎是按块重解码，
/// 定稿的粒度是"块"而不是"句"。</para>
/// </summary>
/// <param name="Text">本次会话累计全文</param>
/// <param name="CommittedLength">稳定前缀长度（[0, Text.Length]）</param>
/// <param name="Revision">单调递增的版本号</param>
public readonly record struct VoiceTranscript(string Text, int CommittedLength, int Revision)
{
    /// <summary>空快照（会话开始前的占位）</summary>
    public static readonly VoiceTranscript Empty = new("", 0, 0);

    /// <summary>未定稿尾部（可能被下一次快照整体改写）</summary>
    public string Tail => CommittedLength >= Text.Length ? "" : Text.Substring(CommittedLength);

    /// <summary>已定稿前缀（不会变）</summary>
    public string Committed => Text.Length <= CommittedLength ? Text : Text.Substring(0, CommittedLength);
}
