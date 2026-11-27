using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SideDesk.Services;

/// <summary>
/// WPF <see cref="FlowDocument"/> → Markdown 子集（便签去 WebView 的回写侧）：与 <see cref="MarkdownFlowRenderer"/>
/// 成对，构成「所见即所得编辑 ⇄ Markdown 存储」的双向桥。存储仍是 Markdown（DB content 列不动、图片引用不动、
/// 存量零迁移），编辑面是 RichTextBox。
///
/// <para><b>结构还原</b>靠渲染侧挂的标记，不靠视觉反推：<see cref="Block.Tag"/>（<see cref="FlowBlockMeta"/>）还原
/// 标题级别 / 围栏语言 / 引用 / 分割线 / 列表有序性；<c>Run.FontFamily==Consolas</c> 还原行内代码；
/// <c>Image.Tag</c> 或失败占位容器的 <c>image-ref:</c> 标记还原图片 URL；<c>Hyperlink.NavigateUri.OriginalString</c> 保真链接。</para>
///
/// <para><b>归一化</b>：用户在 RichTextBox 里造出的、Markdown 子集表达不了的属性（颜色 / 字号 / 下划线 / 对齐等）
/// 一律丢弃；空段落不产出（段落由 <c>\n\n</c> 分隔已足够）。因此往返在子集内稳定，子集外有损——这是既定取舍。</para>
///
/// <para>internal：不属公有 API，故不进 registry.json（沿 <c>UiTokens</c> 先例）。</para>
/// </summary>
internal static class FlowDocumentMarkdownWriter
{
    /// <summary>把整篇文档序列化为 Markdown（末尾不留多余空行）。null 返回空串。</summary>
    public static string Write(FlowDocument? doc)
    {
        if (doc == null) return string.Empty;
        var sb = new StringBuilder();
        foreach (var block in doc.Blocks) WriteBlock(sb, block);
        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static void WriteBlock(StringBuilder sb, Block block)
    {
        switch (block)
        {
            case Paragraph p:
                WriteParagraph(sb, p);
                break;
            case List list:
                WriteList(sb, list, indent: 0);
                break;
            case Table table:
                WriteTable(sb, table);
                break;
            case BlockUIContainer bui:
                // hr：渲染侧用 BlockUIContainer(Border) + Tag("hr")（Paragraph 非 FrameworkContentElement，画不了主题线）
                if ((bui.Tag as FlowBlockMeta)?.Kind == "hr") sb.Append("---\n\n");
                break;
            case Section sec when sec.Tag is DetailsState dstate:
                WriteDetails(sb, sec, dstate);   // 折叠块 <details>
                break;
            case Section sec:
                // 引用块：dev 渲染侧用带 Tag("quote") 的 Section（非 Paragraph）承载
                if ((sec.Tag as FlowBlockMeta)?.Kind == "quote") WriteQuote(sb, sec);
                else foreach (var b in sec.Blocks) WriteBlock(sb, b);
                break;
            default:
                break;   // 未知块：忽略
        }
    }

    private static void WriteParagraph(StringBuilder sb, Paragraph p)
    {
        var meta = p.Tag as FlowBlockMeta;
        switch (meta?.Kind)
        {
            case "hr":
                sb.Append("---\n\n");
                return;
            case "code":
            {
                // 代码块：取纯文本（不加行内标记），围栏包裹；语言来自渲染侧标记
                var code = PlainText(p.Inlines).TrimEnd('\r', '\n');
                sb.Append("```").Append(meta!.Info ?? string.Empty).Append('\n')
                  .Append(code).Append("\n```\n\n");
                return;
            }
            case "h":
            {
                // 标题的粗体是段落级（渲染侧设 FontWeight=Bold），Run 会继承到 → 必须抑制，否则回写成 "# **Title**"
                var text = InlineMarkdown(p.Inlines, suppressEmphasis: true).Trim();
                if (text.Length == 0) return;   // 空标题不产出
                sb.Append('#', Math.Clamp(meta!.Level, 1, 6)).Append(' ').Append(text).Append("\n\n");
                return;
            }
            case "quote":
            {
                // 引用的斜体是段落级（渲染侧设 FontStyle=Italic），Run 会继承到 → 必须抑制，否则回写成 "> *q*"
                var text = InlineMarkdown(p.Inlines, suppressEmphasis: true).TrimEnd('\r', '\n');
                if (text.Length == 0) return;
                foreach (var line in text.Split('\n'))
                    sb.Append("> ").Append(line.TrimEnd('\r')).Append('\n');
                sb.Append('\n');
                return;
            }
            default:
            {
                var text = InlineMarkdown(p.Inlines).TrimEnd('\r', '\n');
                if (string.IsNullOrWhiteSpace(text)) return;   // 空段落不产出
                sb.Append(text).Append("\n\n");
                return;
            }
        }
    }

    /// <summary>引用块（渲染侧是带 Tag("quote") 的 Section）：内部块先各自回写，再逐行前缀 "&gt; "。</summary>
    private static void WriteQuote(StringBuilder sb, Section sec)
    {
        var inner = new StringBuilder();
        foreach (var b in sec.Blocks) WriteBlock(inner, b);
        var text = inner.ToString().TrimEnd('\r', '\n');
        if (text.Length == 0) return;
        foreach (var line in text.Split('\n'))
            sb.Append("> ").Append(line.TrimEnd('\r')).Append('\n');
        sb.Append('\n');
    }

    /// <summary>折叠块（渲染侧是带 <see cref="DetailsState"/> 的 Section）：还原 <c>&lt;details&gt;&lt;summary&gt;…&lt;/summary&gt;正文&lt;/details&gt;</c>。
    /// 展开态正文在 Section（摘要段之后）、折叠态在 <see cref="DetailsState.Hidden"/>，两处互斥，都遍历即可。</summary>
    private static void WriteDetails(StringBuilder sb, Section sec, DetailsState state)
    {
        // 摘要：三角图标容器会被 InlineMarkdown 忽略（非 Image 的 InlineUIContainer），并抑制段落级粗体
        var summary = state.Summary != null
            ? InlineMarkdown(state.Summary.Inlines, suppressEmphasis: true).Trim()
            : string.Empty;
        sb.Append(state.Open ? "<details open>\n" : "<details>\n")
          .Append("<summary>").Append(summary).Append("</summary>\n\n");

        var inner = new StringBuilder();
        // 正文在 Section（展开）与 Hidden（折叠）两处互斥；历史脏状态可能同一批块残留在两处 → 按引用去重，保证只写一份
        var written = new HashSet<Block>(ReferenceEqualityComparer.Instance);
        foreach (var b in sec.Blocks)
            if (!ReferenceEquals(b, state.Summary) && written.Add(b)) WriteBlock(inner, b);
        foreach (var b in state.Hidden)
            if (written.Add(b)) WriteBlock(inner, b);
        var body = inner.ToString().TrimEnd('\r', '\n');
        if (body.Length > 0) sb.Append(body).Append("\n\n");

        sb.Append("</details>\n\n");
    }

    private static void WriteList(StringBuilder sb, List list, int indent)
    {
        bool ordered = (list.Tag as FlowBlockMeta)?.Kind == "ol";
        var pad = new string(' ', indent);
        int i = 1;
        foreach (var item in list.ListItems)
        {
            string itemText = string.Empty;
            var nested = new List<Block>();
            bool tookFirst = false;
            Paragraph? firstPara = null;
            foreach (var b in item.Blocks)
            {
                if (!tookFirst && b is Paragraph fp)
                {
                    itemText = InlineMarkdown(fp.Inlines);   // 首段落 = 项文本
                    tookFirst = true;
                    firstPara = fp;
                }
                else nested.Add(b);                          // 其余（嵌套列表 / 多段）随后处理
            }

            var body = itemText.TrimEnd('\r', '\n');
            string marker;
            // 待办项：首内联是宿主自绘的勾选框（容器上的 TodoCheckState 给勾选态）→ [ ]/[x]
            var todo = firstPara != null ? TaskStateOf(firstPara) : null;
            if (todo != null)
            {
                marker = todo.Checked ? "- [x] " : "- [ ] ";
                body = body.TrimStart(' ');   // 勾选框不产出文本；旧数据里残留的前导空格归一
                if (body.Length == 0) marker = marker.TrimEnd(' ');   // 刚插入的空待办：不留行尾空格
            }
            // 旧写法：项文本以 ☐/☑ 文本字形前缀（用户手打的）→ [ ]/[x]，同样归一标记后的前导空格
            else if (body.StartsWith("☑ ")) { marker = "- [x] "; body = body.Substring(2).TrimStart(' '); }
            else if (body.StartsWith("☐ ")) { marker = "- [ ] "; body = body.Substring(2).TrimStart(' '); }
            else if (ordered) { marker = i + ". "; }
            else marker = "- ";

            sb.Append(pad).Append(marker).Append(body).Append('\n');
            i++;
            foreach (var nb in nested)
            {
                if (nb is List nl) WriteList(sb, nl, indent + 2);
                else WriteBlock(sb, nb);
            }
        }
        if (indent == 0) sb.Append('\n');   // 顶层列表结束补空行，与后续块分隔
    }

    /// <summary>项首的待办勾选态（宿主自绘矢量框）；不是待办项则 null。只看首个内联。</summary>
    private static TodoCheckState? TaskStateOf(Paragraph p) =>
        p.Inlines.FirstInline is InlineUIContainer { Tag: TodoCheckState st } ? st : null;

    private static void WriteTable(StringBuilder sb, Table table)
    {
        var rows = new List<List<string>>();
        bool header = true;   // 首行是表头：渲染侧给表头段落设了 FontWeight=Bold，Run 会继承到 → 抑制，避免回写成 "| **a** |"
        foreach (var rg in table.RowGroups)
            foreach (var row in rg.Rows)
            {
                var cells = new List<string>();
                foreach (var cell in row.Cells)
                {
                    var cellSb = new StringBuilder();
                    foreach (var b in cell.Blocks)
                        if (b is Paragraph cp) cellSb.Append(InlineMarkdown(cp.Inlines, suppressEmphasis: header));
                    cells.Add(EscapeCell(cellSb.ToString().Trim()));
                }
                rows.Add(cells);
                header = false;
            }
        if (rows.Count == 0) return;

        int cols = 0;
        foreach (var r in rows) cols = Math.Max(cols, r.Count);
        if (cols == 0) return;

        AppendRow(sb, rows[0], cols);              // 首行作表头
        sb.Append('|');
        for (int c = 0; c < cols; c++) sb.Append(" --- |");
        sb.Append('\n');
        for (int r = 1; r < rows.Count; r++) AppendRow(sb, rows[r], cols);
        sb.Append('\n');
    }

    private static void AppendRow(StringBuilder sb, List<string> cells, int cols)
    {
        sb.Append('|');
        for (int c = 0; c < cols; c++)
            sb.Append(' ').Append(c < cells.Count ? cells[c] : string.Empty).Append(" |");
        sb.Append('\n');
    }

    private static string EscapeCell(string s) => s.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

    // ------------------------------------------------------------------
    // 内联 → Markdown
    // ------------------------------------------------------------------
    // suppressEmphasis：标题/引用段落级已带粗/斜体，其 Run 会继承到这些属性；回写时抑制
    // 行内粗/斜/删除线包裹（否则会重复加 ** // ~~），但仍保留行内代码/链接/图片。
    private static string InlineMarkdown(InlineCollection inlines, bool suppressEmphasis = false)
    {
        var sb = new StringBuilder();
        foreach (var inline in inlines) AppendInlineMarkdown(sb, inline, suppressEmphasis);
        return sb.ToString();
    }

    private static void AppendInlineMarkdown(StringBuilder sb, Inline inline, bool suppressEmphasis)
    {
        switch (inline)
        {
            case Run r:
                sb.Append(RunMarkdown(r, suppressEmphasis));
                break;
            case LineBreak:
                sb.Append('\n');
                break;
            case Hyperlink hl:   // Hyperlink : AnchoredBlock : Span，必须先于 Span 匹配
            {
                var url = hl.NavigateUri?.OriginalString ?? string.Empty;
                sb.Append('[').Append(InlineMarkdown(hl.Inlines, suppressEmphasis)).Append("](").Append(url);
                // 还原「打开方式」标题（sdlink=<browserId>|<profileId>）；普通链接无 Tag，不写标题（向后兼容）
                var linkTitle = (hl.Tag as StickyLinkMeta)?.ToTitle();
                if (!string.IsNullOrEmpty(linkTitle)) sb.Append(" \"").Append(linkTitle).Append('\"');
                sb.Append(')');
                break;
            }
            case InlineUIContainer iuc when iuc.Child is SquareHitTriangle:
                break;   // 折叠块三角图标：纯交互视觉（展开/折叠开关），回写不产出文本——显式忽略而非落 default 隐式跳过
            case InlineUIContainer iuc when iuc.Child is Image img:
                sb.Append("![](").Append(img.Tag as string ?? string.Empty).Append(')');
                break;
            case InlineUIContainer iuc when (iuc.Tag as string) is { } imageRef && imageRef.StartsWith(MarkdownFlowRenderer.ImageReferenceTagPrefix, StringComparison.Ordinal):
                sb.Append("![](").Append(imageRef.Substring(MarkdownFlowRenderer.ImageReferenceTagPrefix.Length)).Append(')');
                break;
            case InlineUIContainer iuc when (iuc.Tag as string) is { } mt && mt.StartsWith(MarkdownFlowRenderer.MathTagPrefix, StringComparison.Ordinal):
                sb.Append('$').Append(mt.Substring(MarkdownFlowRenderer.MathTagPrefix.Length)).Append('$');   // 行内公式还原 TeX
                break;
            case Span span:   // Bold/Italic/Underline 等
                sb.Append(SpanMarkdown(span, suppressEmphasis));
                break;
            default:
                break;
        }
    }

    private static string SpanMarkdown(Span span, bool suppressEmphasis)
    {
        var inner = InlineMarkdown(span.Inlines, suppressEmphasis);
        if (inner.Length == 0 || suppressEmphasis) return inner;
        if (span is Bold) return "**" + inner + "**";
        if (span is Italic) return "*" + inner + "*";
        // 删除线：渲染侧把 ~~x~~ 挂在 Span.TextDecorations（Run 不继承该属性），故须在 Span 级识别
        if (HasStrike(span.TextDecorations)) return "~~" + inner + "~~";
        return inner;   // Underline / 普通 Span：子集不支持下划线，原样返回内容
    }

    private static string RunMarkdown(Run r, bool suppressEmphasis)
    {
        var text = r.Text ?? string.Empty;
        if (text.Length == 0) return string.Empty;
        // 行内代码：渲染侧用 Consolas 字体标记（代码块走 PlainText，不经这里）
        if (r.FontFamily?.Source == MarkdownFlowRenderer.MonospaceFamily) return "`" + text + "`";
        if (suppressEmphasis) return text;   // 标题/引用：段落级粗斜体已被 Run 继承，不重复包裹
        if (HasStrike(r.TextDecorations)) text = "~~" + text + "~~";
        if (r.FontWeight == FontWeights.Bold) text = "**" + text + "**";
        if (r.FontStyle == FontStyles.Italic) text = "*" + text + "*";
        return text;
    }

    private static bool HasStrike(TextDecorationCollection? decos)
    {
        if (decos == null || decos.Count == 0) return false;
        foreach (var td in decos)
            if (td.Location == TextDecorationLocation.Strikethrough) return true;
        return false;
    }

    // ------------------------------------------------------------------
    // 内联 → 纯文本（代码块用：不加任何 Markdown 标记）
    // ------------------------------------------------------------------
    private static string PlainText(InlineCollection inlines)
    {
        var sb = new StringBuilder();
        foreach (var inline in inlines) AppendPlainText(sb, inline);
        return sb.ToString();
    }

    private static void AppendPlainText(StringBuilder sb, Inline inline)
    {
        switch (inline)
        {
            case Run r: sb.Append(r.Text ?? string.Empty); break;
            case LineBreak: sb.Append('\n'); break;
            case InlineUIContainer iuc when iuc.Child is Image img:
                sb.Append("![](").Append(img.Tag as string ?? string.Empty).Append(')');
                break;
            case InlineUIContainer iuc when (iuc.Tag as string) is { } imageRef && imageRef.StartsWith(MarkdownFlowRenderer.ImageReferenceTagPrefix, StringComparison.Ordinal):
                sb.Append("![](").Append(imageRef.Substring(MarkdownFlowRenderer.ImageReferenceTagPrefix.Length)).Append(')');
                break;
            case Span span:
                foreach (var i in span.Inlines) AppendPlainText(sb, i);
                break;
            default: break;
        }
    }
}
