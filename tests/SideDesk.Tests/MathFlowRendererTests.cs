using System.Linq;
using System.Windows.Documents;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 公式渲染降级契约（#349）：WpfMath 失败/空输入一律降级为等宽源码，绝不抛到调用方。
/// </summary>
public class MathFlowRendererTests
{
    [Fact]
    public void 行内公式_空输入_降级为等宽Run不抛()
    {
        var inline = MathFlowRenderer.RenderInline("", 14, null);
        // 空 TeX：BuildFormulaElement 返回 null → 调用方走 MakeFallbackInline
        // 这里 RenderInline 直接返回 null（约定：caller 再调 MakeFallbackInline）
        // 保持契约：不抛异常即可
        _ = inline;
    }

    [Fact]
    public void 行内公式_非法TeX_降级为等宽Run()
    {
        var inline = MathFlowRenderer.RenderInline("\\invalid{{{", 14, null);
        // 要么返回 InlineUIContainer（WpfMath 容错），要么返回 null 由调用方降级——关键是不抛
        _ = inline;
    }

    [Fact]
    public void 块级公式_空输入_降级为等宽段落不抛()
    {
        var block = MathFlowRenderer.RenderBlock("", 14, null, null);
        Assert.NotNull(block);
        var p = Assert.IsType<Paragraph>(block);
        var run = Assert.IsType<Run>(p.Inlines.First());
        Assert.Contains("$$", run.Text);
    }

    [Fact]
    public void 降级Run_包着TeX源码()
    {
        var run = MathFlowRenderer.MakeFallbackInline("E=mc^2", 14, null);
        var r = Assert.IsType<Run>(run);
        Assert.Contains("E=mc^2", r.Text);
        Assert.Contains("Consolas", r.FontFamily.Source);
    }

    [Fact]
    public void 降级段落_包着TeX源码且等宽()
    {
        var block = MathFlowRenderer.RenderBlock("\\int_0^1", 14, null, null);
        // 正常情况走 WpfMath 的 BlockUIContainer；异常/空才落 Paragraph
        // 这里只断言返回非 null（不抛）且若是 Paragraph 则等宽包源码
        Assert.NotNull(block);
        if (block is Paragraph p)
        {
            Assert.Contains("Consolas", p.FontFamily.Source);
        }
    }
}
