using System;
using System.Net.Http;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>HttpLog 纯函数：URI 凭据脱敏 / Authorization 通用脱敏 / 超长截断</summary>
    public class HttpLogTests
    {
        // ---------- RedactUri ----------

        [Fact]
        public void RedactUri_Null_ReturnsEmpty()
            => Assert.Equal("", HttpLog.RedactUri(null));

        [Fact]
        public void RedactUri_NoQuery_ReturnsAsIs()
            => Assert.Equal("https://api.example.com/console/teams", HttpLog.RedactUri(new Uri("https://api.example.com/console/teams")));

        [Fact]
        public void RedactUri_TrailingQuestionMark_ReturnsAsIs()
            => Assert.Equal("https://x.com/a?", HttpLog.RedactUri(new Uri("https://x.com/a?")));

        [Theory]
        [InlineData("https://x.com/d?access_token=abcdefghij&foo=bar", "https://x.com/d?access_token=abcd****&foo=bar")]
        [InlineData("https://x.com/d?token=SECRETVALUE123", "https://x.com/d?token=SECR****")]
        [InlineData("https://x.com/d?X-Amz-Signature=abcdef0123456789", "https://x.com/d?X-Amz-Signature=abcd****")]
        [InlineData("https://x.com/d?x-amz-credential=AKIA1234567890/svc", "https://x.com/d?x-amz-credential=AKIA****")]
        public void RedactUri_SensitiveParams_Masked(string input, string expected)
            => Assert.Equal(expected, HttpLog.RedactUri(new Uri(input)));

        [Theory]
        [InlineData("https://x.com/d?access_token=abcd")]
        [InlineData("https://x.com/d?access_token=")]
        [InlineData("https://x.com/d?foo=bar&baz=qux")]
        [InlineData("https://x.com/d?flag")]
        public void RedactUri_ShortOrNormalValues_Unchanged(string input)
            => Assert.Equal(input, HttpLog.RedactUri(new Uri(input)));

        // ---------- FormatAuth ----------

        [Fact]
        public void FormatAuth_NoHeader_ReturnsEmpty()
            => Assert.Equal("", HttpLog.FormatAuth(new HttpRequestMessage()));

        [Fact]
        public void FormatAuth_BearerLongToken_Masked()
        {
            var req = new HttpRequestMessage();
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig");
            Assert.Equal(" [Auth: Bearer eyJh****]", HttpLog.FormatAuth(req));
        }

        [Fact]
        public void FormatAuth_OssV1Signature_Masked()
        {
            var req = new HttpRequestMessage();
            req.Headers.TryAddWithoutValidation("Authorization", "OSS AKIDEXAMPLE:1234567890abcdef/20260920/cn/svc");
            Assert.Equal(" [Auth: OSS AKID****]", HttpLog.FormatAuth(req));
        }

        [Fact]
        public void FormatAuth_AwsSigV4_Masked()
        {
            var req = new HttpRequestMessage();
            req.Headers.TryAddWithoutValidation("Authorization",
                "AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20260920");
            Assert.Equal(" [Auth: AWS4-HMAC-SHA256 Cred****]", HttpLog.FormatAuth(req));
        }

        [Fact]
        public void FormatAuth_ShortCredential_Unchanged()
        {
            var req = new HttpRequestMessage();
            req.Headers.TryAddWithoutValidation("Authorization", "Basic abcdef");
            Assert.Equal(" [Auth: Basic abcdef]", HttpLog.FormatAuth(req));
        }

        [Fact]
        public void FormatAuth_SpacelessLongToken_Masked()
        {
            var req = new HttpRequestMessage();
            req.Headers.TryAddWithoutValidation("Authorization", "0123456789ABCDEF");
            Assert.Equal(" [Auth: 01234567****]", HttpLog.FormatAuth(req));
        }

        // ---------- Truncate ----------

        [Theory]
        [InlineData(null, "(empty)")]
        [InlineData("", "(empty)")]
        [InlineData("{}", "{}")]
        public void Truncate_Basics(string? input, string expected)
            => Assert.Equal(expected, HttpLog.Truncate(input));

        [Fact]
        public void Truncate_ExactlyAtLimit_Unchanged()
        {
            string s = new('x', 4000);
            Assert.Equal(s, HttpLog.Truncate(s));
        }

        [Fact]
        public void Truncate_OverLimit_PrefixAndMarker()
        {
            string s = new('y', 4001);
            string result = HttpLog.Truncate(s);
            Assert.StartsWith(new string('y', 4000), result);
            Assert.EndsWith("[truncated, total length 4001]", result);
        }
    }
}
