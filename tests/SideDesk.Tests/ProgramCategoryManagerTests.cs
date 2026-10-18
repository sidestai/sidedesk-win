using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// ProgramCategoryManager.GetDisplayName：分类名 → i18n 显示名映射。
    /// 测试宿主可能有/无词典（取决于 Content 传递），断言"映射发生了"而非具体值。
    /// </summary>
    public class ProgramCategoryManagerTests
    {
        [Theory]
        [InlineData("教育")]
        [InlineData("学习")]
        [InlineData("工作")]
        [InlineData("娱乐")]
        [InlineData("生活")]
        [InlineData("交友")]
        [InlineData("忽略")]
        [InlineData("未分类")]
        public void GetDisplayName_KnownCategories_ReturnsNonEmpty(string category)
        {
            var result = ProgramCategoryManager.GetDisplayName(category);
            Assert.False(string.IsNullOrEmpty(result), $"分类「{category}」显示名为空");
        }

        [Theory]
        [InlineData("自定义分类")]
        [InlineData("Unknown")]
        public void GetDisplayName_UnknownCategory_ReturnsInput(string category)
            => Assert.Equal(category, ProgramCategoryManager.GetDisplayName(category));

        [Fact]
        public void AvailableCategories_AllHaveDisplayName()
        {
            foreach (var cat in ProgramCategoryManager.AvailableCategories)
            {
                var display = ProgramCategoryManager.GetDisplayName(cat);
                Assert.False(string.IsNullOrEmpty(display), $"分类「{cat}」没有显示名");
            }
        }

        [Fact]
        public void GetDisplayName_KnownVsUnknown_Differ()
        {
            // 已知分类的显示名不应等于"未分类"的显示名（映射有效）
            var work = ProgramCategoryManager.GetDisplayName("工作");
            var uncategorized = ProgramCategoryManager.GetDisplayName("未分类");
            Assert.NotEqual(work, uncategorized);
        }
    }
}
