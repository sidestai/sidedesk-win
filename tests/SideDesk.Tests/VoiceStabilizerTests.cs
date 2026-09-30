using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>水位线状态机（ADR-0014）：去重叠合并 / 整段权威替换 / 陈旧 revision 丢弃 / 水位线单调</summary>
    public class VoiceStabilizerTests
    {
        [Fact]
        public void 空状态_快照为空()
        {
            var s = new VoiceStabilizer();
            Assert.Equal("", s.Current.Text);
            Assert.Equal(0, s.Current.CommittedLength);
        }

        [Fact]
        public void 临时块_首块全收_水位线到末尾()
        {
            var s = new VoiceStabilizer();
            Assert.True(s.CommitChunk("今天天气"));
            Assert.Equal("今天天气", s.Current.Text);
            Assert.Equal(4, s.Current.CommittedLength);
            Assert.Equal("", s.Current.Tail);
        }

        [Fact]
        public void 临时块_尾首重叠被去掉()
        {
            var s = new VoiceStabilizer(minOverlapChars: 2, maxOverlapChars: 8);
            s.CommitChunk("我今天想吃红烧肉");
            // 下一块带 300ms 音频重叠 → 转写结果会重复上一块的尾巴
            Assert.True(s.CommitChunk("红烧肉晚上一起吃饭"));
            Assert.Equal("我今天想吃红烧肉晚上一起吃饭", s.Current.Text);
        }

        [Fact]
        public void 临时块_整块都是重叠_不记空账()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("你好世界");
            int rev = s.Current.Revision;
            Assert.False(s.CommitChunk("世界"));      // 纯重复，无新增
            Assert.Equal("你好世界", s.Current.Text);
            Assert.Equal(rev, s.Current.Revision);    // revision 不动
        }

        [Fact]
        public void 窗口部分结果_替换未定稿尾部_水位线不动()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("今天我");
            int committed = s.Current.CommittedLength;
            Assert.True(s.ApplyPartial("想吃红烧肉", revision: 1));
            Assert.Equal("今天我", s.Current.Committed);
            Assert.Equal("想吃红烧肉", s.Current.Tail);
            Assert.Equal(committed, s.Current.CommittedLength);
        }

        [Fact]
        public void 陈旧revision_被丢弃()
        {
            var s = new VoiceStabilizer();
            s.ApplyPartial("红烧肉", revision: 5);
            Assert.False(s.ApplyPartial("回锅肉", revision: 3));   // 慢到的旧结果不能回改新文本
            Assert.Equal("红烧肉", s.Current.Tail);
        }

        [Fact]
        public void 整段定稿_替换本段临时块与窗口()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("我今天想吃");
            s.ApplyPartial("红烧肉", revision: 1);
            // 整段权威结果与临时切分不一致 → 必须整体替换，不能追加
            Assert.True(s.SealSegment("我今天想吃红烧肉。"));
            Assert.Equal("我今天想吃红烧肉。", s.Current.Text);
            Assert.Equal(s.Current.Text.Length, s.Current.CommittedLength);  // 全定稿
        }

        [Fact]
        public void 整段定稿_既往段不被吞掉()
        {
            var s = new VoiceStabilizer();
            s.SealSegment("第一句。");
            s.CommitChunk("第二句");
            Assert.True(s.SealSegment("第二句。"));
            Assert.Equal("第一句。第二句。", s.Current.Text);
        }

        [Fact]
        public void Seal_把未定稿尾部并入定稿()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("今天");
            s.ApplyPartial("想吃红烧肉", revision: 1);
            var t = s.Seal();
            Assert.Equal("今天想吃红烧肉", t.Text);
            Assert.Equal(t.Text.Length, t.CommittedLength);
        }

        /// <summary>
        /// 回归（集成测试实测暴露）：收尾时**尾部恰好为空**也必须推进 revision。
        ///
        /// <para>发布出的快照里，revision 是"发布序号"而非"内容变更计数"。若尾部为空就不推进，
        /// 收尾那一帧的 revision 会与上一帧相同，按"不大于已见值即丢弃"消费的编排层会把它丢掉——
        /// 而尾部非空时这一帧的文本已经变了，丢的就是**尾句**。</para>
        /// </summary>
        [Fact]
        public void Seal_尾部为空也推进revision()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("今天");
            int before = s.Current.Revision;

            var t = s.Seal();

            Assert.Equal("今天", t.Text);
            Assert.True(t.Revision > before, $"Seal 未推进 revision：{before} → {t.Revision}（终态帧会被消费端丢弃）");
        }

        /// <summary>
        /// 段末权威文本**不更短**时可注入前缀不回退。注意这条**只是半个契约** ——
        /// 它覆盖的是"权威结果不比临时块短"的场合，所以从来没能发现另一条路径上的回退
        /// （见下面那条）。留着它是因为这是最常见的路径。
        /// </summary>
        [Fact]
        public void 水位线_段末不更短时_可注入前缀不回退()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("甲");
            int c1 = s.Current.CommittedLength;
            s.ApplyPartial("乙", revision: 1);
            Assert.True(s.Current.CommittedLength >= c1);
            s.CommitChunk("丙");
            Assert.True(s.Current.CommittedLength >= c1);
            s.SealSegment("甲丙");
            Assert.True(s.Current.CommittedLength >= c1);
        }

        // ---------- 两条水位线的契约（ADR-0014，2026-09-28 重新表述）----------
        //
        // 早先只有一条 CommittedLength，文档却按"不再被修订"描述它 —— 实现与契约对不上。
        // 现在拆成两条：SealedLength（只含已封段，单调不减、逐字不变）与
        // CommittedLength（可注入，当前段内可有界回退）。下面三条钉住它们的关系。

        /// <summary>
        /// **段末权威比临时块累积更短**时可注入前缀会回退 —— 这是实测真的会发生的事
        /// （整段会话里出现过 21 → 18），不是构造出来的极端。
        /// 回退**有界**：它退不到不可变前缀以下。
        /// </summary>
        [Fact]
        public void 段末权威更短_可注入前缀回退_但退不到不可变前缀以下()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("今天天气");
            var before = s.Current;
            Assert.Equal(4, before.CommittedLength);
            Assert.Equal(0, before.SealedLength);

            // 段末给的是整段权威结果，比临时块累积短
            s.SealSegment("今天");
            var after = s.Current;

            Assert.True(after.CommittedLength < before.CommittedLength,
                "本用例要的就是回退没发生——场景没构造出来，断言就白写了");
            Assert.Equal(2, after.CommittedLength);
            Assert.Equal(2, after.SealedLength);

            // 夹逼不变式：不可变 ≤ 可注入 ≤ 全文
            Assert.InRange(after.SealedLength, 0, after.CommittedLength);
            Assert.InRange(after.CommittedLength, 0, after.Text.Length);
        }

        /// <summary>不可变前缀单调不减，且**已封段的文本在后续快照里逐字保留**。</summary>
        [Fact]
        public void 已封段文本_后续快照逐字保留()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("甲");
            s.SealSegment("甲");                       // 第一段封定
            string sealed1 = s.Current.Sealed;
            Assert.Equal("甲", sealed1);

            s.CommitChunk("乙丙丁");                    // 第二段的临时块
            s.SealSegment("乙");                       // 权威更短 → 可注入前缀回退
            var now = s.Current;

            Assert.True(now.SealedLength >= sealed1.Length,
                $"不可变前缀后退：{sealed1.Length} → {now.SealedLength}");
            Assert.True(now.Text.StartsWith(sealed1, StringComparison.Ordinal),
                $"已封段文本被改动：旧的不可变前缀「{sealed1}」不再是新全文「{now.Text}」的前缀");
        }

        [Fact]
        public void revision_单调递增()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("甲");
            int r1 = s.Current.Revision;
            s.ApplyPartial("乙", revision: 1);
            int r2 = s.Current.Revision;
            s.SealSegment("甲乙");
            Assert.True(r2 > r1);
            Assert.True(s.Current.Revision > r2);
        }

        [Fact]
        public void Reset_清空全部()
        {
            var s = new VoiceStabilizer();
            s.CommitChunk("甲");
            s.ApplyPartial("乙", revision: 1);
            s.Reset();
            Assert.Equal("", s.Current.Text);
            Assert.Equal(0, s.Current.CommittedLength);
            Assert.Equal(0, s.Current.SealedLength);
            Assert.Equal(0, s.Current.Revision);
        }
    }
}
