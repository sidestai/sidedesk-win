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

        [Fact]
        public void 水位线_单调不减()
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
            Assert.Equal(0, s.Current.Revision);
        }
    }
}
