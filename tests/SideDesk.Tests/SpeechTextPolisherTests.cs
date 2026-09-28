using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 整理文字的规则层（ADR-0014）。分两组：
    /// <list type="bullet">
    /// <item><b>该删的删</b>——语气词、整分句水词、结巴重复、标点规整。</item>
    /// <item><b>不该删的必须留</b>——这是更重要的那组：把用户的实义词删掉是"它改我说话"，
    /// 比不去水词糟糕得多，所以每个宽松规则都配一条反向断言。</item>
    /// </list>
    /// </summary>
    public class SpeechTextPolisherTests
    {
        // ---------- 该删的删 ----------

        [Fact]
        public void 句首语气词_被剥掉()
        {
            var r = SpeechTextPolisher.Polish("嗯，我们今天开会");
            Assert.Equal("我们今天开会", r.Text);
            Assert.True(r.RemovedCount >= 1);
        }

        [Fact]
        public void 句首语气词_不带标点也剥()
        {
            Assert.Equal("我们今天开会", SpeechTextPolisher.Polish("嗯我们今天开会").Text);
        }

        [Fact]
        public void 句首语气词连串_一起剥()
        {
            Assert.Equal("我们走吧", SpeechTextPolisher.Polish("嗯嗯呃我们走吧").Text);
        }

        [Fact]
        public void 整分句就是水词_整句丢弃()
        {
            // 「那个」被逗号夹住 = 典型的口头语插入，不是指代
            Assert.Equal("我们走吧", SpeechTextPolisher.Polish("那个，我们走吧").Text);
        }

        [Fact]
        public void 水词短语连续重复_整分句丢弃()
        {
            Assert.Equal("我想说", SpeechTextPolisher.Polish("那个那个那个，我想说").Text);
        }

        [Fact]
        public void 结巴重复_并成一次()
        {
            Assert.Equal("我觉得这个方案可以", SpeechTextPolisher.Polish("我我我觉得这个这个方案可以").Text);
        }

        [Fact]
        public void 连词重复_并成一次()
        {
            Assert.Equal("就是我觉得", SpeechTextPolisher.Polish("就是就是我觉得").Text);
        }

        [Fact]
        public void 标点连写_并成一个()
        {
            Assert.Equal("你好。", SpeechTextPolisher.Polish("你好。。。").Text);
        }

        [Fact]
        public void 逗号句号混写_取句末终结符()
        {
            Assert.Equal("你好。再见", SpeechTextPolisher.Polish("你好。，再见").Text);
        }

        [Fact]
        public void 中日韩字符间的空格_被吃掉()
        {
            Assert.Equal("今天开会", SpeechTextPolisher.Polish("今天 开会").Text);
        }

        [Fact]
        public void 词间英文空格_保留()
        {
            Assert.Equal("hello world", SpeechTextPolisher.Polish("hello world").Text);
        }

        // ---------- 不该删的必须留 ----------

        [Fact]
        public void 实义的那个_不动()
        {
            // 「那个项目」里的「那个」是指代，删了就改人说话了
            Assert.Equal("那个项目很好", SpeechTextPolisher.Polish("那个项目很好").Text);
        }

        [Fact]
        public void 实义的这个_不动()
        {
            Assert.Equal("这个方案可以", SpeechTextPolisher.Polish("这个方案可以").Text);
        }

        [Fact]
        public void 正常叠词_谢谢_不动()
        {
            Assert.Equal("谢谢", SpeechTextPolisher.Polish("谢谢").Text);
        }

        [Fact]
        public void 正常叠词_刚刚_不动()
        {
            Assert.Equal("我刚刚到", SpeechTextPolisher.Polish("我刚刚到").Text);
        }

        [Fact]
        public void 连词然后_不在默认水词表_不动()
        {
            // 红线 #16：「然后」「就是」既可能是水词也可能是实义连接，默认词典只收纯口头语，
            // 因此「然后」仅在重复时才折叠（见上），单独出现一律保留
            Assert.Equal("然后我们走吧", SpeechTextPolisher.Polish("然后我们走吧").Text);
        }

        [Fact]
        public void 额度_不被剥成_度()
        {
            // 「额」有意不收进语气词表——它是「额度」「额外」的词首
            Assert.Equal("额度不够了", SpeechTextPolisher.Polish("额度不够了").Text);
        }

        [Fact]
        public void 英文标识符_不被改动()
        {
            Assert.Equal("调用 SpeechTextPolisher.Polish", SpeechTextPolisher.Polish("调用 SpeechTextPolisher.Polish").Text);
        }

        // ---------- 兜底 ----------

        [Fact]
        public void 整句被剥空_回落原文而不是空串()
        {
            var r = SpeechTextPolisher.Polish("嗯");
            Assert.Equal("嗯", r.Text);
            Assert.Equal(0, r.RemovedCount);
        }

        [Fact]
        public void 空输入_返回空()
        {
            Assert.Equal("", SpeechTextPolisher.Polish("").Text);
            Assert.Equal("", SpeechTextPolisher.Polish(null).Text);
        }

        [Fact]
        public void 已通顺的文本_不变()
        {
            var text = "今天的会议改到下午三点，请准时参加。";
            var r = SpeechTextPolisher.Polish(text);
            Assert.Equal(text, r.Text);
            Assert.Equal(0, r.RemovedCount);
        }

        [Fact]
        public void Changed_反映是否真的动了文本()
        {
            Assert.True(SpeechTextPolisher.Polish("嗯，我们开会").Changed);
            Assert.False(SpeechTextPolisher.Polish("我们去开会").Changed);
        }

        // ---------- 自定义词典 ----------

        [Fact]
        public void 自定义词表_可扩充语气词()
        {
            var options = new SpeechPolishOptions
            {
                Interjections = new[] { "哈" },
                FillerPhrases = System.Array.Empty<string>(),
                RepeatCollapseWords = System.Array.Empty<string>(),
            };
            Assert.Equal("我们走", SpeechTextPolisher.Polish("哈我们走", options).Text);
        }

        [Fact]
        public void 词表长度越界项_被忽略而不是误删()
        {
            // 单字词表里混进 4 字项：长度越界应被丢弃，不能当成 4 字语气词去匹配
            var options = new SpeechPolishOptions
            {
                Interjections = new[] { "嗯", "这是四个字" },
                FillerPhrases = System.Array.Empty<string>(),
                RepeatCollapseWords = System.Array.Empty<string>(),
            };
            Assert.Equal("这是四个字的句子", SpeechTextPolisher.Polish("嗯这是四个字的句子", options).Text);
        }

        [Fact]
        public void 空数组词表_回落内置默认()
        {
            // tuning.json 里留着空的 [] 是扩展点，语义是"没配"而不是"清空词典"
            var fromTuning = SpeechPolishOptions.FromTuning();
            Assert.NotEmpty(fromTuning.Interjections);
            Assert.NotEmpty(fromTuning.FillerPhrases);
            Assert.NotEmpty(fromTuning.RepeatCollapseWords);
        }
    }
}
