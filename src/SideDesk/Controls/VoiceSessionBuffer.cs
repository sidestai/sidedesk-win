using SideDesk.Framework;
using System;
using SideDesk.Services.Voice;

namespace SideDesk.Controls
{
    /// <summary>
    /// 语音会话文本缓冲（ADR-0014）：编排层持有的唯一文本源，把引擎的快照与 SAPI 的整句追加
    /// 统一成"当前全文 + 水位线 + 版本号"。
    ///
    /// <para>与 <see cref="VoiceStabilizer"/> 的分工：状态机在引擎层做**归并**（去重叠、权威替换），
    /// 本类在编排层做**接收与去重**（丢弃陈旧 revision、把 SAPI 的整句当稳定文本追加）。
    /// 两者不重复：引擎可以有多个，缓冲只有一个。</para>
    ///
    /// <para>非线程安全：调用方须在 UI 线程使用（引擎事件已经 <c>UiDispatch.Send</c> 切过来）。</para>
    /// </summary>
    internal sealed class VoiceSessionBuffer
    {
        /// <summary>当前累计全文</summary>
        public string Text { get; private set; } = "";

        /// <summary>已定稿前缀长度（<c>[SealedLength, Text.Length]</c>）：可安全注入，**但当前段内仍可能被段末替换回退**</summary>
        public int CommittedLength { get; private set; }

        /// <summary>**不可变**前缀长度（<c>[0, CommittedLength]</c>）：只含已封段文本，单调不减</summary>
        public int SealedLength { get; private set; }

        /// <summary>单调递增版本号，用于丢弃乱序快照</summary>
        public int Revision { get; private set; }

        /// <summary>
        /// 应用引擎快照。**只丢严格更旧的 revision**（不是"不大于"）：相等 revision 的帧照样应用。
        ///
        /// <para>用 <c>&lt;</c> 而非 <c>&lt;=</c> 是刻意的：快照的 revision 由引擎保证"内容变了才推进"，
        /// 万一哪天这个保证破了，用 <c>&lt;=</c> 会把一帧**内容已变**的快照静默丢掉（典型症状是尾句丢失），
        /// 而用 <c>&lt;</c> 最多是重复应用一次同样的文本——两种失败模式的代价完全不对等。</para>
        /// </summary>
        public bool Apply(VoiceTranscript t)
        {
            if (t.Revision < Revision) return false;
            Text = t.Text ?? "";
            CommittedLength = Math.Clamp(t.CommittedLength, 0, Text.Length);
            // SealedLength 是 CommittedLength 的下界（见 VoiceTranscript 的契约），
            // 夹在 [0, CommittedLength] 里保住 "Sealed <= Committed <= Text" 这条不变式
            SealedLength = Math.Clamp(t.SealedLength, 0, CommittedLength);
            Revision = t.Revision;
            return true;
        }

        /// <summary>
        /// 整句追加（SAPI 等非流式引擎的唯一通道）：整句即稳定，两条水位线随之推到末尾。
        /// </summary>
        public bool AppendSentence(string sentence)
        {
            if (string.IsNullOrEmpty(sentence)) return false;
            Text += sentence;
            CommittedLength = Text.Length;
            SealedLength = Text.Length;
            Revision++;
            return true;
        }

        /// <summary>取走全量文本并清空（会话结束时的唯一出口）。</summary>
        public string TakeFinal()
        {
            var s = Text;
            Reset();
            return s;
        }

        /// <summary>会话边界：清空全部状态。</summary>
        public void Reset()
        {
            Text = "";
            CommittedLength = 0;
            SealedLength = 0;
            Revision = 0;
        }

        /// <summary>当前快照（供注入路径与整理文字读）</summary>
        public VoiceTranscript Snapshot() => new(Text, CommittedLength, Revision, SealedLength);
    }
}
