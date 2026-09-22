using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>BaiduPanFile.FormatSize：字节转可读文本（纯函数）</summary>
    public class FormatSizeTests
    {
        [Theory]
        [InlineData(0, "0 B")]
        [InlineData(1, "1 B")]
        [InlineData(1023, "1023 B")]
        [InlineData(1024, "1.0 KB")]
        [InlineData(1536, "1.5 KB")]
        [InlineData(1048576, "1.0 MB")]
        [InlineData(1572864, "1.5 MB")]
        [InlineData(1073741824, "1.00 GB")]
        [InlineData(1610612736, "1.50 GB")]
        public void FormatSize_CommonSizes(long bytes, string expected)
            => Assert.Equal(expected, BaiduPanFile.FormatSize(bytes));

        [Theory]
        [InlineData(-1)]
        [InlineData(-1024)]
        public void FormatSize_Negative_ReturnsRawBytes(long bytes)
            => Assert.Equal($"{bytes} B", BaiduPanFile.FormatSize(bytes));
    }
}
