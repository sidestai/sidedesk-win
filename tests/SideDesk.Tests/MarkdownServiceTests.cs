using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 便签 Markdown 渲染契约（#87）：Markdig 转换是纯函数，这里把「前端依赖的输出形状」钉死——
/// 围栏 → mermaid 容器（源码进 data 属性）、普通围栏 → language-x（Prism 约定）、
/// 公式 → KaTeX 占位、代码块内的 $ 与 # 不被误判、正文转义。
/// </summary>
public class MarkdownServiceTests
{
    [Fact]
    public void 管道表格_渲染为table与表头()
    {
        var html = MarkdownService.ToHtml("| a | b |\n|---|---|\n| 1 | 2 |\n");
        Assert.Contains("<table>", html);
        Assert.Contains("<th>a</th>", html);
        Assert.Contains("<td>1</td>", html);
    }

    [Fact]
    public void 任务列表_渲染出复选框()
    {
        var html = MarkdownService.ToHtml("- [x] 做完\n- [ ] 没做\n");
        Assert.Contains("type=\"checkbox\"", html);
        Assert.Contains("checked", html);
    }

    [Fact]
    public void 自动链接_裸网址成a标签()
    {
        var html = MarkdownService.ToHtml("见 https://example.com/x 说明");
        Assert.Contains("<a href=\"https://example.com/x\">", html);
    }

    [Fact]
    public void mermaid围栏_成容器且源码进data属性_不残留pre()
    {
        var html = MarkdownService.ToHtml("```mermaid\ngraph TD; A-->B;\n```\n");
        Assert.Contains("<div class=\"mermaid\" data-mermaid-source=\"graph TD; A--&gt;B;", html);
        Assert.DoesNotContain("<pre>", html);
        Assert.DoesNotContain("<code", html);
    }

    [Theory]
    [InlineData("mermaid")]
    [InlineData("Mermaid")]
    [InlineData("MERMAID")]
    [InlineData("mermaid ")]
    public void mermaid围栏_识别大小写与空白(string info)
    {
        var html = MarkdownService.ToHtml($"```{info}\ngraph TD; A-->B;\n```\n");
        Assert.Contains("class=\"mermaid\"", html);
    }

    [Fact]
    public void 普通围栏_保持language约定供Prism高亮()
    {
        var html = MarkdownService.ToHtml("```csharp\nvar a = 1;\n```\n");
        Assert.Contains("<pre><code class=\"language-csharp\">", html);
        Assert.DoesNotContain("class=\"mermaid\"", html);
    }

    [Fact]
    public void mermaid源码含引号与尖括号_被正确转义不破出属性()
    {
        var html = MarkdownService.ToHtml("```mermaid\ngraph TD; A[\"引号\"] --> B;\n```\n");
        Assert.DoesNotContain("A[\"引号\"]", html);   // 原始双引号不得出现在属性值里
        Assert.Contains("&quot;引号&quot;", html);
    }

    [Fact]
    public void 代码块内的美元符号_不被当公式()
    {
        var html = MarkdownService.ToHtml("```bash\necho $HOME $USER\n```\n");
        Assert.DoesNotContain("katex-src", html);
        Assert.Contains("$HOME", html);
    }

    [Fact]
    public void 行内代码内的美元符号_不被当公式()
    {
        var html = MarkdownService.ToHtml("价格是 `$5` 美元");
        Assert.DoesNotContain("katex-src", html);
        Assert.Contains("<code>$5</code>", html);
    }

    [Fact]
    public void 行内公式_成KaTeX占位并带原始TeX()
    {
        var html = MarkdownService.ToHtml("质能方程 $E = mc^2$ 很著名");
        Assert.Contains("class=\"katex-src\"", html);
        Assert.Contains("data-tex=\"E = mc^2\"", html);
    }

    [Fact]
    public void 块级公式_成块级KaTeX占位()
    {
        var html = MarkdownService.ToHtml("$$\n\\int_0^1 x\\,dx\n$$\n");
        Assert.Contains("katex-src katex-block", html);
        Assert.Contains("data-tex=", html);
    }

    [Fact]
    public void 正文HTML标签_原样放行_安全性交由渲染页CSP兜底()
    {
        // Markdown 语义本就允许内联 HTML（GitHub / VS Code 预览同此姿态，codex 亦然），
        // 所以这里**故意不转义**。安全性由渲染页的 CSP 兜住（script-src 'self' 且不含
        // 'unsafe-inline' → 内联 <script> 与 onerror= 这类内联处理器都不执行；
        // frame-src 'none' / img-src 'self' data: 同理）。CSP 本身的约束在
        // MarkdownPreviewHostTests 里断言——两处合起来才是完整的安全契约。
        var html = MarkdownService.ToHtml("正常文字 <script>alert(1)</script> 结束");
        Assert.Contains("<script>", html);

        // 反过来：代码块里的 HTML 必须转义（那是"展示代码"，不是"执行标签"）
        var code = MarkdownService.ToHtml("```html\n<script>alert(1)</script>\n```\n");
        Assert.DoesNotContain("<script>", code);
        Assert.Contains("&lt;script&gt;", code);
    }

    [Fact]
    public void 标题与引用_正常渲染()
    {
        var html = MarkdownService.ToHtml("# 标题\n\n> 引用一行\n");
        Assert.Contains("<h1", html);
        Assert.Contains("标题", html);
        Assert.Contains("<blockquote>", html);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n  ")]
    public void 空输入_返回空串不抛(string? markdown)
    {
        Assert.Equal("", MarkdownService.ToHtml(markdown));
    }

    [Fact]
    public void 输出不含硬编码中文文案()
    {
        // 渲染产物里只应出现用户自己的内容：任何新增的固定文案（如"复制""加载中"）都不该混进 HTML
        var html = MarkdownService.ToHtml("```mermaid\ngraph TD; A-->B;\n```\n\n| a |\n|---|\n| 1 |\n");
        foreach (var banned in new[] { "复制", "加载中", "渲染失败", "预览" })
            Assert.DoesNotContain(banned, html);
    }
}
