using System;
using System.Threading;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 便签超链接「打开方式」元数据（issue #456）：钉住 <see cref="StickyLinkMeta"/> 的标题编解码互逆，
/// 以及 markdown → FlowDocument → markdown 往返时浏览器 / Profile 承载在链接标题里不丢失、普通链接不被污染。
/// FlowDocument 线程亲和，渲染 + 回写在同一 STA 线程体内完成。
/// </summary>
public class StickyLinkMetaTests
{
    [Theory]
    [InlineData("sdlink=abc|def", "abc", "def")]
    [InlineData("sdlink=abc|", "abc", null)]
    [InlineData("sdlink=|def", null, "def")]
    [InlineData("sdlink=abc", "abc", null)]
    public void FromTitle_解析浏览器与Profile(string title, string? browser, string? profile)
    {
        var meta = StickyLinkMeta.FromTitle(title);
        Assert.NotNull(meta);
        Assert.Equal(browser, meta!.BrowserId);
        Assert.Equal(profile, meta.ProfileId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("普通标题")]     // 非本前缀 → 视作普通链接标题
    [InlineData("sdlink=")]      // 前缀但两者皆空 → 无意义，返回 null
    [InlineData("sdlink=|")]
    public void FromTitle_非元数据返回null(string? title)
    {
        Assert.Null(StickyLinkMeta.FromTitle(title));
    }

    [Fact]
    public void ToTitle_两者皆空返回null()
    {
        var meta = new StickyLinkMeta(null, null);
        Assert.True(meta.IsEmpty);
        Assert.Null(meta.ToTitle());
    }

    [Theory]
    [InlineData("abc", "def", "sdlink=abc|def")]
    [InlineData("abc", null, "sdlink=abc|")]
    [InlineData(null, "def", "sdlink=|def")]
    public void ToTitle_编码浏览器与Profile(string? browser, string? profile, string expected)
    {
        Assert.Equal(expected, new StickyLinkMeta(browser, profile).ToTitle());
    }

    [Theory]
    [InlineData("abc", "def")]
    [InlineData("abc", null)]
    [InlineData(null, "def")]
    public void 往返_FromTitle与ToTitle互逆(string? browser, string? profile)
    {
        var original = new StickyLinkMeta(browser, profile);
        var parsed = StickyLinkMeta.FromTitle(original.ToTitle());
        Assert.NotNull(parsed);
        Assert.Equal(original.BrowserId, parsed!.BrowserId);
        Assert.Equal(original.ProfileId, parsed.ProfileId);
    }

    /// <summary>markdown → Render → Write，全程在 STA 线程内。</summary>
    private static string RoundTrip(string md)
    {
        string result = string.Empty;
        var t = new Thread(() =>
        {
            var doc = MarkdownFlowRenderer.ToFlowDocument(md);
            result = FlowDocumentMarkdownWriter.Write(doc);
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        return result;
    }

    [Fact]
    public void 链接标题往返_承载浏览器Profile不丢失()
    {
        const string input = "[文字](https://e.com/x \"sdlink=b1|p1\")";
        var md = RoundTrip(input);
        Assert.Equal(input, md);                       // 零漂移：标题原样还原
        Assert.Contains("sdlink=b1|p1", md);
    }

    [Fact]
    public void 仅浏览器往返_标题保留()
    {
        const string input = "[t](https://e.com/x \"sdlink=b1|\")";
        Assert.Equal(input, RoundTrip(input));
    }

    [Fact]
    public void 普通链接往返_不写标题()
    {
        const string input = "[文字](https://e.com/x)";
        var md = RoundTrip(input);
        Assert.Equal(input, md);
        Assert.DoesNotContain("sdlink=", md);          // 无元数据 → 不追加标题（向后兼容存量普通链接）
    }
}
