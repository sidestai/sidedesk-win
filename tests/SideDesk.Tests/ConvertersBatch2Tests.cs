using System.Globalization;
using SideDesk;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>剩余 4 个未覆盖的 XAML 值转换器（纯计算路径）</summary>
    public class ConvertersBatch2Tests
    {
        private static readonly CultureInfo C = CultureInfo.InvariantCulture;

        // ---------- MetricLabelConverter ----------

        [Fact]
        public void MetricLabel_AppendsColon()
            => Assert.Equal("CPU:", new MetricLabelConverter().Convert("CPU", typeof(string), null, C));

        [Fact]
        public void MetricLabel_EmptyString_StillAppendsColon()
            => Assert.Equal(":", new MetricLabelConverter().Convert("", typeof(string), null, C));

        // ---------- IntToCornerRadiusConverter ----------

        [Fact]
        public void IntToCornerRadius_ValidInt()
        {
            var r = (System.Windows.CornerRadius)new IntToCornerRadiusConverter().Convert(8, typeof(System.Windows.CornerRadius), null, C);
            Assert.Equal(8, r.TopLeft);
            Assert.Equal(8, r.TopRight);
            Assert.Equal(8, r.BottomLeft);
            Assert.Equal(8, r.BottomRight);
        }

        [Fact]
        public void IntToCornerRadius_NonInt_ReturnsZero()
        {
            var r = (System.Windows.CornerRadius)new IntToCornerRadiusConverter().Convert("abc", typeof(System.Windows.CornerRadius), null, C);
            Assert.Equal(0, r.TopLeft);
        }

        // ---------- IntToThicknessConverter ----------

        [Fact]
        public void IntToThickness_Default_AllSides()
        {
            var t = (System.Windows.Thickness)new IntToThicknessConverter().Convert(5, typeof(System.Windows.Thickness), null, C);
            Assert.Equal(5, t.Left); Assert.Equal(5, t.Top); Assert.Equal(5, t.Right); Assert.Equal(5, t.Bottom);
        }

        [Fact]
        public void IntToThickness_Vertical()
        {
            var t = (System.Windows.Thickness)new IntToThicknessConverter().Convert(5, typeof(System.Windows.Thickness), "vertical", C);
            Assert.Equal(0, t.Left); Assert.Equal(5, t.Top); Assert.Equal(0, t.Right); Assert.Equal(5, t.Bottom);
        }

        [Fact]
        public void IntToThickness_Bottom()
        {
            var t = (System.Windows.Thickness)new IntToThicknessConverter().Convert(5, typeof(System.Windows.Thickness), "bottom", C);
            Assert.Equal(0, t.Left); Assert.Equal(0, t.Top); Assert.Equal(0, t.Right); Assert.Equal(5, t.Bottom);
        }

        [Fact]
        public void IntToThickness_Horizontal()
        {
            var t = (System.Windows.Thickness)new IntToThicknessConverter().Convert(5, typeof(System.Windows.Thickness), "horizontal", C);
            Assert.Equal(5, t.Left); Assert.Equal(0, t.Top); Assert.Equal(5, t.Right); Assert.Equal(0, t.Bottom);
        }

        // ---------- StringToSolidColorBrushConverter ----------

        [Fact]
        public void StringToBrush_ValidHex_ReturnsBrush()
        {
            var b = (System.Windows.Media.SolidColorBrush)new StringToSolidColorBrushConverter().Convert("#FF0000", typeof(System.Windows.Media.Brush), null, C);
            Assert.Equal(255, b.Color.R);
            Assert.Equal(0, b.Color.G);
        }

        [Fact]
        public void StringToBrush_Empty_ReturnsFallback()
        {
            var result = new StringToSolidColorBrushConverter().Convert("", typeof(System.Windows.Media.Brush), null, C);
            Assert.NotNull(result); // 不崩溃即可
        }

        [Fact]
        public void StringToBrush_Invalid_ReturnsFallback()
        {
            var result = new StringToSolidColorBrushConverter().Convert("not-a-color", typeof(System.Windows.Media.Brush), null, C);
            Assert.NotNull(result);
        }
    }
}
