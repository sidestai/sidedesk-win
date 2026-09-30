namespace SideDesk.Services.Voice;

/// <summary>
/// 流式会话文本快照（ADR-0014）。
///
/// <para><b>两个水位线，语义不同，别混用</b>：</para>
/// <list type="bullet">
/// <item><see cref="SealedLength"/> —— <b>真正不可变</b>的前缀长度。它只覆盖**已封段**的文本：
/// 段一旦 <c>SealSegment</c> 就并入既往文本，此后逐字不变，**单调不减**。
/// 落库、对外发布、任何"要求永不变动"的消费方用它。</item>
/// <item><see cref="CommittedLength"/> —— <b>已定稿、可注入</b>的前缀长度。它把**当前段的临时块**
/// 也算作已定稿（这是"边说边出字"能成立的前提）。但段末的整段权威结果会**整体替换**本段累积，
/// 替换后的文本若更短，这个数就会**回退** —— 实测出现过 <c>21 → 18</c>。</item>
/// </list>
///
/// <para><b>回退是有界的</b>：<c>SealedLength &lt;= CommittedLength &lt;= Text.Length</c> 恒成立，
/// 且 <see cref="CommittedLength"/> **永不退到 <see cref="SealedLength"/> 以下**。
/// 也就是说"陈述过一次就不再改"的部分（已封段）与"可能被段末替换"的部分（当前段）被明确分开，
/// 前者有硬保证，后者没有。</para>
///
/// <para><b>为什么不是一个数字</b>：早先只有一个 <c>CommittedLength</c>，文档却按"不再被修订"
/// 去描述它，于是实现与契约对不上 —— <c>VoiceSessionBuffer</c> 里那句
/// <c>Math.Clamp(t.CommittedLength, 0, Text.Length)</c> 就是这个矛盾的补丁。
/// 与其让每个消费方各自防御，不如把两个语义分开写清楚。
/// 量化代理指标见 <c>VoiceAbHarnessTests.CountRewrites</c>（它数的"回改"里就包含段末替换这一项）。</para>
///
/// <para><b>Revision 单调递增</b>：用于让消费端丢弃乱序/陈旧结果（例如慢到的部分解码结果）。
/// 因果对照腾讯云实时 ASR 的 <c>sentence_id</c> 与 <c>sentence_type</c>（0=不确定 / 1=确定）：
/// 本结构把「确定/不确定」表达成水位线，而非逐句状态位——因为本地引擎是按块重解码，
/// 定稿的粒度是"块"而不是"句"。</para>
/// </summary>
/// <param name="Text">本次会话累计全文</param>
/// <param name="CommittedLength">已定稿前缀长度（<c>[SealedLength, Text.Length]</c>）：可安全注入，但当前段内仍可能被段末替换回退</param>
/// <param name="Revision">单调递增的版本号</param>
/// <param name="SealedLength">**不可变**前缀长度（<c>[0, CommittedLength]</c>）：只含已封段文本，单调不减</param>
public readonly record struct VoiceTranscript(string Text, int CommittedLength, int Revision, int SealedLength)
{
    /// <summary>空快照（会话开始前的占位）</summary>
    public static readonly VoiceTranscript Empty = new("", 0, 0, 0);

    /// <summary>未定稿尾部（可能被下一次快照整体改写）</summary>
    public string Tail => CommittedLength >= Text.Length ? "" : Text.Substring(CommittedLength);

    /// <summary>已定稿前缀（**当前段内仍可能被段末替换回退**；要真正不变的部分用 <see cref="Sealed"/>）</summary>
    public string Committed => Text.Length <= CommittedLength ? Text : Text.Substring(0, CommittedLength);

    /// <summary>**不可变**前缀（已封段的文本）：本次会话内逐字不变。</summary>
    public string Sealed => Text.Length <= SealedLength ? Text : Text.Substring(0, SealedLength);
}
