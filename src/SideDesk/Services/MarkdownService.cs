using System.IO;
using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace SideDesk.Services;

/// <summary>
/// Markdown → HTML（#87 便签渲染，纯函数无 WPF 依赖，可直接单测）：
/// 解析放 C# 侧（Markdig，MIT）而非页面侧——本机没有可随包分发的 JS 解析器构建，
/// 且解析结果需要可断言（单测覆盖围栏/表格/公式/转义），前端只负责「把 HTML 画出来 + 跑三个库」。
///
/// 与前端渲染页的契约（见 resources/mdview/app.js）：
/// - <c>```mermaid</c> 围栏 → <c>&lt;div class="mermaid" data-mermaid-source="转义源码"&gt;</c>
///   （mermaid bundle 优先读 data 属性，避免 textContent 的实体解码歧义）
/// - 其余围栏保持 Markdig 默认的 <c>&lt;pre&gt;&lt;code class="language-x"&gt;</c>（Prism 认这个约定）
/// - 数学 → KaTeX 占位元素（只带原始 TeX，排版交给前端；C# 侧产出 KaTeX HTML 既重又难测）
/// </summary>
public static class MarkdownService
{
    private static readonly MarkdownPipeline Pipeline = BuildPipeline();

    /// <summary>Markdown 原文 → HTML 片段（null/空白返回空串，不抛）。</summary>
    public static string ToHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        try
        {
            var document = Markdown.Parse(markdown, Pipeline, null);
            using var writer = new StringWriter();
            var renderer = CreateRenderer(writer);
            renderer.Render(document);
            writer.Flush();
            return writer.ToString();
        }
        catch (Exception ex)
        {
            // 渲染失败不能让便签打不开：退回纯文本段落（前端只做展示，不执行任何标记）
            Framework.RuntimeLog.Warn("StickyMarkdown", $"Markdown 解析失败，降级为纯文本: {ex.Message}");
            return "<pre class=\"md-fallback\">" + System.Net.WebUtility.HtmlEncode(markdown) + "</pre>";
        }
    }

    /// <summary>
    /// 建渲染器并装自定义渲染器。Markdig 1.x 把渲染器配置从 pipeline 移到了渲染器实例上
    /// （`Markdown.ToHtml` 便捷方法拿不到这个钩子），所以这里手工 Parse → Setup → Render。
    /// </summary>
    private static HtmlRenderer CreateRenderer(TextWriter writer)
    {
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        // 围栏渲染器替换：```mermaid 走自定义容器，其余交回默认行为（保住 language-x 约定）
        renderer.ObjectRenderers.ReplaceOrAdd<CodeBlockRenderer>(new MermaidCodeBlockRenderer());
        // 数学渲染器替换：只出占位 + 原始 TeX，前端交给 KaTeX
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlMathInlineRenderer>(new KatexPlaceholderRenderer<MathInline>(block: false));
        renderer.ObjectRenderers.ReplaceOrAdd<HtmlMathBlockRenderer>(new KatexPlaceholderRenderer<MathBlock>(block: true));
        return renderer;
    }

    private static MarkdownPipeline BuildPipeline() =>
        new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()   // GFM 表格 / 任务列表 / 自动链接 / 脚注 / 数学（Mathematics 已含在内）
            .UseSoftlineBreakAsHardlineBreak() // 便签是手写短文本：单换行按换行渲染更符合直觉（笔记不是网页）
            .Build();
}

/// <summary>
/// 代码块渲染：<c>```mermaid</c> 围栏 → mermaid 容器；其余（含缩进代码块）走 Markdig 默认实现，
/// 保证 <c>&lt;pre&gt;&lt;code class="language-csharp"&gt;</c> 这类 Prism 认得的输出不变。
/// </summary>
internal sealed class MermaidCodeBlockRenderer : CodeBlockRenderer
{
    protected override void Write(HtmlRenderer renderer, CodeBlock obj)
    {
        // Info 为空（未标注语言的围栏）时按非 mermaid 处理
        if (obj is FencedCodeBlock fenced
            && (fenced.Info?.ToString()?.Trim() ?? string.Empty).Equals("mermaid", StringComparison.OrdinalIgnoreCase))
        {
            renderer.EnsureLine();
            renderer.Write("<div class=\"mermaid\" data-mermaid-source=\"");
            renderer.WriteEscape(fenced.Lines.ToString()); // 属性值转义：源码里的引号/尖括号不会破出属性
            renderer.Write("\"></div>");
            return;
        }
        base.Write(renderer, obj);
    }
}

/// <summary>
/// 数学占位渲染：内联 <c>$…$</c> → <c>&lt;span class="katex-src" data-tex="…"&gt;</c>，
/// 块级 <c>$$…$$</c> → <c>&lt;div class="katex-src katex-block" data-tex="…"&gt;</c>。
/// 代码块与行内代码里的 <c>$</c> 由 Markdig 词法层保证不会被误判（不需要手工保护）。
/// </summary>
internal sealed class KatexPlaceholderRenderer<T> : HtmlObjectRenderer<T> where T : MarkdownObject
{
    private readonly bool _block;

    public KatexPlaceholderRenderer(bool block) => _block = block;

    protected override void Write(HtmlRenderer renderer, T obj)
    {
        var tex = obj switch
        {
            MathInline inline => inline.Content.ToString(),
            MathBlock block => block.Lines.ToString(),
            _ => "",
        };
        if (_block) renderer.Write("<div class=\"katex-src katex-block\" data-tex=\"");
        else renderer.Write("<span class=\"katex-src\" data-tex=\"");
        renderer.WriteEscape(tex);
        renderer.Write(_block ? "\"></div>" : "\"></span>");
    }
}
