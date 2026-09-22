using System;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>主题 v2 样式层（issue #46）：圆角派生纯函数 + C# 令牌回落 + 字号基表完整性</summary>
    public class ThemeV2Tests
    {
        // ---------- DeriveRadii（v2 圆角四档派生） ----------

        [Theory]
        [InlineData(6, 4, 6, 8, 10)]    // Codex：xs/sm/md/lg 近似真实令牌(2/6/8/10)
        [InlineData(10, 8, 10, 12, 14)] // 与历史主题 cornerRadius=10 一致
        [InlineData(8, 6, 8, 10, 12)]
        [InlineData(0, 0, 0, 2, 4)]     // 下限钳位：Small 不为负
        [InlineData(1, 0, 1, 3, 5)]     // 主题给 1：Small 钳 0
        public void DeriveRadii_派生四档(double r, double s, double m, double l, double xl)
        {
            var (rs, rm, rl, rx) = ThemeManager.DeriveRadii(r);
            Assert.Equal(s, rs);
            Assert.Equal(m, rm);
            Assert.Equal(l, rl);
            Assert.Equal(xl, rx);
        }

        [Fact]
        public void DeriveRadii_负值钳位()
        {
            var (s, m, l, x) = ThemeManager.DeriveRadii(-5);
            Assert.True(s >= 0 && m >= 0 && l >= 0 && x >= 0);
        }

        // ---------- 字号基表（与 Typography.xaml 11 键一致） ----------

        [Fact]
        public void BaseFontSizes_覆盖全部11键_基准为Normal13()
        {
            Assert.Equal(11, ThemeManager.BaseFontSizes.Length);
            var normal = Array.Find(ThemeManager.BaseFontSizes, x => x.Key == "FontSizeNormal");
            Assert.Equal(13, normal.BaseSize); // 等比缩放基准（v2 应用时 factor = size/13）
            Assert.All(ThemeManager.BaseFontSizes, x => Assert.StartsWith("FontSize", x.Key));
        }

        // ---------- ThemeTokens.Radius（无 Application 时回落字面量，行为等同改造前） ----------

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(8)]
        [InlineData(10)]
        public void Radius_无Application_回落字面量(double literal)
        {
            var cr = ThemeTokens.Radius(literal);
            Assert.Equal(new System.Windows.CornerRadius(literal), cr);
        }

        [Theory]
        [InlineData(2)]    // 非档位值原样返回
        [InlineData(14)]
        [InlineData(36)]
        public void Radius_非档位值_原样(double literal)
            => Assert.Equal(new System.Windows.CornerRadius(literal), ThemeTokens.Radius(literal));
    }
}
