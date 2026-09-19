using System.Globalization;
using SideDesk;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>XAML 值转换器（纯计算路径）</summary>
    public class ConvertersTests
    {
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;

        [Fact]
        public void IntToString_NoFormat_ReturnsString()
            => Assert.Equal("255", new IntToStringConverter().Convert(255, typeof(string), null, C));

        [Fact]
        public void IntToString_WithFormat_AppliesFormat()
            => Assert.Equal("ff", new IntToStringConverter().Convert(255, typeof(string), "{0:x2}", C));

        [Theory]
        [InlineData("42", 42)]
        [InlineData("abc", 0)]
        [InlineData("", 0)]
        public void IntToString_ConvertBack_ParsesOrZero(string input, int expected)
            => Assert.Equal(expected, new IntToStringConverter().ConvertBack(input, typeof(int), null, C));

        [Fact]
        public void Percent_Rounds()
            => Assert.Equal("13%", new PercentConverter().Convert(12.6, typeof(string), null, C));

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void BoolInverse_RoundTrips(bool input, bool expected)
        {
            var c = new BoolInverseConverter();
            Assert.Equal(expected, c.Convert(input, typeof(bool), null, C));
            Assert.Equal(input, c.ConvertBack(expected, typeof(bool), null, C));
        }

        [Fact]
        public void FontToSpace_ScalesFortyPercent()
        {
            var t = (System.Windows.Thickness)new FontToSpaceConverter().Convert(10, typeof(System.Windows.Thickness), null, C);
            Assert.Equal(0, t.Left);
            Assert.Equal(0, t.Top);
            Assert.Equal(4, t.Right, 3);
            Assert.Equal(0, t.Bottom);
        }

        [Fact]
        public void BoolToFontWeight_TrueIsBold_FalseIsNormal()
        {
            var c = new BoolToFontWeightConverter();
            Assert.Equal(System.Windows.FontWeights.Bold, c.Convert(true, typeof(System.Windows.FontWeight), null, C));
            Assert.Equal(System.Windows.FontWeights.Normal, c.Convert(false, typeof(System.Windows.FontWeight), null, C));
        }

        [Fact]
        public void BoolToFontWeight_ConvertBack()
        {
            var c = new BoolToFontWeightConverter();
            Assert.True((bool)c.ConvertBack(System.Windows.FontWeights.Bold, typeof(bool), null, C));
            Assert.False((bool)c.ConvertBack(System.Windows.FontWeights.Normal, typeof(bool), null, C));
        }
    }
}
