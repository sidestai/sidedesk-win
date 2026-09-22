using System.Windows.Media;
using SideDesk.Controls;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 预览宿主的 CSS 契约（#87）。重点是颜色序：WPF 用 #AARRGGBB、CSS 用 #RRGGBB(AA)，
/// 照搬会让浏览器把 alpha 当红色读——实机就出现了"预览底色变暗红"（#FF1E1E1E 被读成红 255）。
/// 另钉住 CSP 不含 'unsafe-inline' 脚本（Markdown 允许内联 HTML，安全性全靠这条）。
/// </summary>
public class MarkdownPreviewHostTests
{
    [Fact]
    public void 不透明色_输出CSS的RRGGBB序()
    {
        Assert.Equal("#1E1E1E", MarkdownPreviewHost.CssHex(Color.FromRgb(0x1E, 0x1E, 0x1E)));
        Assert.Equal("#3B82F6", MarkdownPreviewHost.CssHex(Color.FromRgb(0x3B, 0x82, 0xF6)));
        Assert.Equal("#FFFFFF", MarkdownPreviewHost.CssHex(Colors.White));
    }

    [Fact]
    public void 半透明色_透明度排在末尾而不是开头()
    {
        // WPF #80FF0000（半透明红）→ CSS 必须写成 #FF000080
        Assert.Equal("#FF000080", MarkdownPreviewHost.CssHex(Color.FromArgb(0x80, 0xFF, 0x00, 0x00)));
        Assert.DoesNotContain("#80FF0000", MarkdownPreviewHost.CssHex(Color.FromArgb(0x80, 0xFF, 0x00, 0x00)));
    }

    [Fact]
    public void CSP_脚本不允许内联且页面不联网()
    {
        Assert.Contains("script-src 'self'", MarkdownPreviewHost.Csp);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", MarkdownPreviewHost.Csp);
        Assert.DoesNotContain("unsafe-eval", MarkdownPreviewHost.Csp);
        Assert.Contains("connect-src 'none'", MarkdownPreviewHost.Csp);
        Assert.Contains("frame-src 'none'", MarkdownPreviewHost.Csp);
    }
}
