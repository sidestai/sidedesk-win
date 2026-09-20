using SideDesk.Framework;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>多语言回退链：测试宿主无词典（langs 未复制到测试输出），验证最底层行为——缺键返回键本身</summary>
    public class LangTests
    {
        [Fact]
        public void T_MissingKey_ReturnsKeyItself()
            => Assert.Equal("test.never.registered.key", Lang.T("test.never.registered.key"));

        [Fact]
        public void TF_MissingKey_FallsBackToKey()
            => Assert.Equal("test.never.fmt.key", Lang.TF("test.never.fmt.key", "参数1", 42));
    }
}
