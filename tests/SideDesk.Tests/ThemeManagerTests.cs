using System.Windows.Media;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>ThemeManager 颜色工具：解析/亮度/混合/透明度（纯函数）</summary>
    public class ThemeManagerTests
    {
        // ---------- ParseColor ----------

        [Theory]
        [InlineData("#FF0000", 255, 0, 0)]
        [InlineData("#00FF00", 0, 255, 0)]
        [InlineData("#0000FF", 0, 0, 255)]
        [InlineData("#FFFFFF", 255, 255, 255)]
        [InlineData("#000000", 0, 0, 0)]
        public void ParseColor_6Digit(string hex, byte r, byte g, byte b)
        {
            var c = ThemeManager.ParseColor(hex);
            Assert.NotNull(c);
            Assert.Equal(r, c!.Value.R);
            Assert.Equal(g, c.Value.G);
            Assert.Equal(b, c.Value.B);
            Assert.Equal(255, c.Value.A); // 6 位无 alpha → 默认不透明
        }

        [Theory]
        [InlineData("#F00", 255, 0, 0)]
        [InlineData("#0F0", 0, 255, 0)]
        [InlineData("#00F", 0, 0, 255)]
        public void ParseColor_3Digit_Shorthand(string hex, byte r, byte g, byte b)
        {
            var c = ThemeManager.ParseColor(hex);
            Assert.NotNull(c);
            Assert.Equal(r, c!.Value.R);
            Assert.Equal(g, c.Value.G);
            Assert.Equal(b, c.Value.B);
        }

        [Fact]
        public void ParseColor_8Digit_WithAlpha()
        {
            var c = ThemeManager.ParseColor("#80FF0000");
            Assert.NotNull(c);
            Assert.Equal(0x80, c!.Value.A);
            Assert.Equal(255, c.Value.R);
            Assert.Equal(0, c.Value.G);
            Assert.Equal(0, c.Value.B);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("#GGGGGG")]
        [InlineData("#12345")]     // 5 位不合法
        [InlineData("#1234567")]   // 7 位不合法
        [InlineData("not-a-color")]
        public void ParseColor_Invalid_ReturnsNull(string? hex)
            => Assert.Null(ThemeManager.ParseColor(hex));

        // ---------- Luminance ----------

        [Theory]
        [InlineData(0, 0, 0, 0.0)]        // 纯黑 = 0
        [InlineData(255, 255, 255, 1.0)]  // 纯白 ≈ 1
        public void Luminance_BlackAndWhite(byte r, byte g, byte b, double expected)
        {
            var lum = ThemeManager.Luminance(Color.FromRgb(r, g, b));
            Assert.Equal(expected, lum, 3);
        }

        [Fact]
        public void Luminance_WhiteIsBrighterThanBlack()
            => Assert.True(
                ThemeManager.Luminance(Colors.White) > ThemeManager.Luminance(Colors.Black));

        [Fact]
        public void Luminance_DarkBackground_IsDark()
        {
            // 深色主题背景 #FF161616 → 亮度应 < 0.5（浅色判定阈值）
            var bg = ThemeManager.ParseColor("#161616")!.Value;
            Assert.True(ThemeManager.Luminance(bg) < 0.5);
        }

        // ---------- Blend ----------

        [Fact]
        public void Blend_T0_ReturnsColorA()
        {
            var a = Color.FromRgb(255, 0, 0);
            var b = Color.FromRgb(0, 0, 255);
            var result = ThemeManager.Blend(a, b, 0.0);
            Assert.Equal(a.R, result.R);
            Assert.Equal(a.B, result.B);
        }

        [Fact]
        public void Blend_T1_ReturnsColorB()
        {
            var a = Color.FromRgb(255, 0, 0);
            var b = Color.FromRgb(0, 0, 255);
            var result = ThemeManager.Blend(a, b, 1.0);
            Assert.Equal(b.R, result.R);
            Assert.Equal(b.B, result.B);
        }

        [Fact]
        public void Blend_T5_IsMidpoint()
        {
            var a = Color.FromRgb(0, 0, 0);
            var b = Color.FromRgb(255, 255, 255);
            var result = ThemeManager.Blend(a, b, 0.5);
            Assert.Equal(127, result.R);  // 约 255/2
            Assert.Equal(127, result.G);
            Assert.Equal(127, result.B);
        }

        // ---------- WithAlpha ----------

        [Theory]
        [InlineData(0.0, 0)]
        [InlineData(1.0, 255)]
        [InlineData(0.5, 127)]
        public void WithAlpha_AlphaMapping(double alpha, byte expected)
        {
            var c = Color.FromRgb(100, 150, 200);
            var result = ThemeManager.WithAlpha(c, alpha);
            Assert.Equal(expected, result.A);
            Assert.Equal(100, result.R);
            Assert.Equal(150, result.G);
            Assert.Equal(200, result.B);
        }
    }
}
