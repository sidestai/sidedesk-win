using SideDesk.Services.Voice;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>文本编辑计划器（ADR-0014）：公共前缀 + 尾部重打 / 超限 / 代理对安全</summary>
    public class TextEditPlanTests
    {
        [Fact]
        public void 纯追加_零退格()
        {
            var p = TextEditPlanner.Compute("", "今天天气不错", 12);
            Assert.Equal(0, p.Backspaces);
            Assert.Equal("今天天气不错", p.ToType);
            Assert.False(p.TooLarge);
        }

        [Fact]
        public void 完全一致_零退格零输入()
        {
            var p = TextEditPlanner.Compute("今天天气不错", "今天天气不错", 12);
            Assert.Equal(0, p.Backspaces);
            Assert.Equal("", p.ToType);
            Assert.False(p.TooLarge);
        }

        [Fact]
        public void 尾部改写_只退差异部分()
        {
            // 已注入"我想吃红烧肉"，目标改成"我想吃牛肉面"
            var p = TextEditPlanner.Compute("我想吃红烧肉", "我想吃牛肉面", 12);
            Assert.Equal(3, p.Backspaces);      // 退掉"红烧肉"
            Assert.Equal("牛肉面", p.ToType);   // 重打"牛肉面"
            Assert.False(p.TooLarge);
        }

        [Fact]
        public void 改口在句首_退到差异点()
        {
            // 「先去看电影」与「先回家吃饭」只有首字「先」相同 ⇒ 退掉后 4 字重打
            var p = TextEditPlanner.Compute("先去看电影", "先回家吃饭", 12);
            Assert.Equal(4, p.Backspaces);
            Assert.Equal("回家吃饭", p.ToType);
        }

        [Fact]
        public void 超限_标记TooLarge且给出真实需求()
        {
            const string injected = "这是一段很长的已经打进去的文本";
            var p = TextEditPlanner.Compute(injected, "完全不一样", 5);
            Assert.True(p.TooLarge);
            // 无公共前缀 ⇒ 需要全退；Backspaces 报告**真实需求**（供调用方判断/记日志），
            // 调用方见 TooLarge 必须走降级，不得直接执行这个退格数。
            Assert.Equal(injected.Length, p.Backspaces);
            Assert.Equal("完全不一样", p.ToType);
        }

        [Fact]
        public void 空目标_全部退掉()
        {
            var p = TextEditPlanner.Compute("打错了", "", 12);
            Assert.Equal(3, p.Backspaces);
            Assert.Equal("", p.ToType);
        }

        [Fact]
        public void 负上限_视作零_且仍报告真实需求()
        {
            var p = TextEditPlanner.Compute("甲乙", "丙丁", -3);
            Assert.True(p.TooLarge);            // 需要 2，上限被钳到 0 ⇒ 超限
            Assert.Equal(2, p.Backspaces);
            Assert.Equal("丙丁", p.ToType);
        }

        [Fact]
        public void 代理对_不在中间切断()
        {
            // emoji 是高位+低位两个码元；切点落在低位代理时必须整个码点退掉
            const string injected = "好的😀";
            const string target = "好的";
            var p = TextEditPlanner.Compute(injected, target, 12);
            Assert.Equal(2, p.Backspaces);      // 😀 占两个码元，一起退
            Assert.Equal("", p.ToType);

            // 反向：目标里加上 emoji
            var q = TextEditPlanner.Compute("好的", injected, 12);
            Assert.Equal(0, q.Backspaces);
            Assert.Equal("😀", q.ToType);
        }

        [Fact]
        public void null_视作空串()
        {
            var p = TextEditPlanner.Compute(null!, null!, 12);
            Assert.Equal(0, p.Backspaces);
            Assert.Equal("", p.ToType);
            Assert.False(p.TooLarge);
        }
    }
}
