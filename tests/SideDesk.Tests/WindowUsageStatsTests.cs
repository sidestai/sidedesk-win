using System;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>窗口使用统计纯函数：时长格式化 / 域名提取</summary>
    public class WindowUsageStatsTests
    {
        // ---------- FormatDuration ----------

        [Fact]
        public void FormatDuration_OverHour_HoursAndMinutes()
            => Assert.Equal("1h 30m", WindowUsageStats.FormatDuration(new TimeSpan(1, 30, 0)));

        [Fact]
        public void FormatDuration_Minutes_WithSeconds()
            => Assert.Equal("5m 30s", WindowUsageStats.FormatDuration(new TimeSpan(0, 5, 30)));

        [Fact]
        public void FormatDuration_Minutes_WithoutSeconds()
            => Assert.Equal("5m", WindowUsageStats.FormatDuration(new TimeSpan(0, 5, 30), showSeconds: false));

        [Fact]
        public void FormatDuration_SecondsOnly()
            => Assert.Equal("42s", WindowUsageStats.FormatDuration(new TimeSpan(0, 0, 42)));

        [Fact]
        public void FormatDuration_Zero()
            => Assert.Equal("0s", WindowUsageStats.FormatDuration(TimeSpan.Zero));

        // ---------- ExtractDomain ----------

        [Theory]
        [InlineData("https://www.github.com/dotnet/runtime", "github.com")]
        [InlineData("https://github.com/dotnet", "github.com")]
        [InlineData("https://api.sidedesk.bigjing.com/console/teams", "api.sidedesk.bigjing.com")]
        [InlineData("http://a.b/c?d=e", "a.b")]
        [InlineData("https://x.com?a=1", "x.com")]
        [InlineData("HTTPS://WWW.EXAMPLE.COM/P", "EXAMPLE.COM")]
        public void ExtractDomain_Urls(string input, string expected)
            => Assert.Equal(expected, WindowUsageStats.ExtractDomain(input));

        [Theory]
        [InlineData("github.com")]
        [InlineData("plain text")]
        [InlineData("")]
        [InlineData(null)]
        public void ExtractDomain_NoScheme_ReturnsEmpty(string? input)
            => Assert.Equal(string.Empty, WindowUsageStats.ExtractDomain(input!));
    }
}
