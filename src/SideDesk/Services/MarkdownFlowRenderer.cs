using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WBlock = System.Windows.Documents.Block;

namespace SideDesk.Services;

/// <summary>块级结构标记（挂在 <see cref="System.Windows.Documents.Block.Tag"/>）：供 <c>FlowDocumentMarkdownWriter</c> 无损回写还原标题级别 / 围栏语言 / 引用 / 分割线 / 列表有序性。渲染视觉不读它，纯元数据（对 #349 只读预览惰性无副作用）。</summary>
internal sealed record FlowBlockMeta(string Kind, int Level = 0, string? Info = null);

/// <summary>
/// Markdig AST → WPF FlowDocument（#349 便签/记事 Markdown 预览去 WebView2）：
/// 纯原生矢量渲染，正文/列表/表格/代码/引用/图片/链接全走 WPF 元素。
///
/// <para><b>公式</b>（<c>$…$</c> / <c>$$…$$</c>）委托 <see cref="MathFlowRenderer"/>（WpfMath）；
/// <b>mermaid 围栏</b>（<c>```mermaid</c>）由 <see cref="MermaidRenderEngine"/> 异步填图，
/// 本类只放带 <c>Tag</c> 标记的占位容器。</para>
///
/// <para><b>图片</b>：<c>sd-mdview.local</c> 虚拟主机引用反解为本地文件路径（<see cref="NoteImageService"/>），
/// 其余 http(s) 外链异步加载、失败显 alt 文本。不等同旧 CSP 的 <c>img-src 'self'</c>——
/// 原生 WPF 不受浏览器同源策略约束，但加载失败必须降级而非空白。</para>
/// </summary>
public static class MarkdownFlowRenderer
{
    private static readonly MarkdownPipeline Pipeline = BuildPipeline();

    /// <summary>mermaid 占位容器的 Tag 前缀（控制层据此找到并异步填图）</summary>
    internal const string MermaidTagPrefix = "mermaid:";

    /// <summary>行内公式容器的 Tag 前缀：挂原始 TeX，供 <c>FlowDocumentMarkdownWriter</c> 回写还原 <c>$…$</c>（防存量便签公式经 WYSIWYG 编辑存盘丢失）。</summary>
    internal const string MathTagPrefix = "math:";

    /// <summary>等宽字体族（代码块 / 行内代码）；<c>FlowDocumentMarkdownWriter</c> 据此把行内代码回写为反引号。值与既有字面量一致，视觉零变。</summary>
    internal const string MonospaceFamily = "Consolas, Courier New, monospace";

    private static MarkdownPipeline BuildPipeline() =>
        new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .UseSoftlineBreakAsHardlineBreak()
            .Build();

    /// <summary>Markdown 原文 → FlowDocument（null/空白返回空文档，不抛）。
    /// <paramref name="foregroundKey"/> 非空时按宿主自定面取色（如恒为浅黄的便签传 BrushStickyNoteText），
    /// 否则沿用应用主题（深色编辑器 / #349 只读预览）。</summary>
    public static FlowDocument ToFlowDocument(string? markdown, string? foregroundKey = null)
    {
        var ctx = RenderContext.Create(foregroundKey);
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI, system-ui, sans-serif"),
            FontSize = ctx.FontSize,
            Foreground = ctx.FgBrush,
            PagePadding = new Thickness(8, 4, 8, 6),
            TextAlignment = TextAlignment.Left,
        };
        if (string.IsNullOrWhiteSpace(markdown)) return doc;

        try
        {
            // 折叠块 <details> 先整段抽出换成占位符（规避 Markdig 把它按空行拆成兄弟块），正文回调递归解析
            ctx.DetailsBody = bodyMd => ParseBodyBlocks(bodyMd, ctx);
            var preprocessed = DetailsBlock.Extract(markdown, ctx.Details);
            var md = Markdown.Parse(preprocessed, Pipeline);
            foreach (var block in md)
                AppendBlock(block, doc.Blocks, ctx);
        }
        catch (Exception ex)
        {
            // 渲染失败不能让便签打不开：退回纯文本段落
            Framework.RuntimeLog.Warn("StickyMarkdown", $"Markdown 原生渲染失败，降级纯文本: {ex.Message}");
            doc.Blocks.Add(new Paragraph(new Run(markdown)) { Foreground = ctx.FgBrush });
        }
        return doc;
    }

    // ============================== 块级 ==============================

    private static void AppendBlock(MdBlock block, BlockCollection target, RenderContext ctx)
    {
        switch (block)
        {
            case MathBlock math:
                var mathBlk = MathFlowRenderer.RenderBlock(math.Lines.ToString(), ctx.FontSize, ctx.FgBrush, ctx.CodeBgBrush);
                if (mathBlk != null) target.Add(mathBlk);
                break;
            case HeadingBlock h:
                target.Add(MakeHeading(h, ctx));
                break;
            case ParagraphBlock p:
                if (TryMakeDetails(p, ctx, out var details))
                    target.Add(details!);
                else
                    target.Add(MakeParagraph(p, ctx));
                break;
            case ListBlock list:
                target.Add(MakeList(list, ctx));
                break;
            case QuoteBlock q:
                target.Add(MakeQuote(q, ctx));
                break;
            case FencedCodeBlock fenced when IsMermaid(fenced):
                target.Add(MakeMermaidPlaceholder(fenced, ctx));
                break;
            case CodeBlock code:
                target.Add(MakeCodeBlock(code, ctx));
                break;
            case ThematicBreakBlock:
                target.Add(MakeThematicBreak(ctx));
                break;
            case Markdig.Extensions.Tables.Table table:
                target.Add(MakeTable(table, ctx));
                break;
            case HtmlBlock html:
                target.Add(MakeHtmlFallback(html, ctx));
                break;
            case ContainerBlock container:
                foreach (var child in container)
                    AppendBlock(child, target, ctx);
                break;
        }
    }

    private static Paragraph MakeHeading(HeadingBlock h, RenderContext ctx)
    {
        var level = Math.Clamp(h.Level, 1, 6);
        var size = ctx.FontSize * (1.0 + (6 - level) * 0.18);
        var p = new Paragraph
        {
            FontSize = size,
            FontWeight = level <= 3 ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = ctx.FgBrush,
            // 紧凑面（编辑器）收紧标题上下边距，与正文行距一致（issue #356「行距再近 20%」）
            Margin = new Thickness(0, level <= 2 ? (ctx.Compact ? 6 : 10) : (ctx.Compact ? 3 : 6), 0, ctx.Compact ? 2 : 4),
            Tag = new FlowBlockMeta("h", Level: level),
        };
        AppendInlines(h.Inline, p.Inlines, ctx);
        return p;
    }

    private static Paragraph MakeParagraph(ParagraphBlock p, RenderContext ctx)
    {
        var para = new Paragraph
        {
            // 紧凑面（编辑器/黄便签）段落下边距 6→2：中文字体自然行距（ascent+descent≈1.32em，无 lineGap）
            // 已无法再压（压小会裁字），故走「收紧段间距」这条安全路径实现行间更近（issue #356）。
            Margin = new Thickness(0, 0, 0, ctx.Compact ? 2 : 6),
            Foreground = ctx.FgBrush,
        };
        // 段首字面字形先走归一（命中则已把剩余内联渲染完）
        if (TryAppendLegacyTodo(p.Inline, para.Inlines, ctx)) return para;
        AppendInlines(p.Inline, para.Inlines, ctx);
        return para;
    }

    /// <summary>段首若是字面 ☐/☑ 前缀（早期版本写坏的任务项、或用户手打的字形）：
    /// 吃掉前缀改插矢量勾选框，其余内联照常渲染——让它同样可点击，回写时归一回 "- [ ]"/"- [x]"（旧数据自愈）。
    /// 前缀后没有空格也认（历史缺陷曾把 "- [ ] x" 写成 "- ☐x"）。非段首字形不处理。</summary>
    private static bool TryAppendLegacyTodo(ContainerInline? inlines, InlineCollection target, RenderContext ctx)
    {
        if (inlines?.FirstChild is not LiteralInline lit) return false;
        var text = lit.Content.ToString();
        if (text.Length == 0 || !TodoCheckBox.IsGlyph(text[0])) return false;

        target.Add(TodoCheckBox.Build(text[0] == TodoCheckBox.CheckedGlyph, ctx));
        var rest = text.Substring(1).TrimStart(' ');
        if (rest.Length > 0) target.Add(new Run(rest) { Foreground = ctx.FgBrush });
        for (var child = lit.NextSibling; child != null; child = child.NextSibling) AppendInline(child, target, ctx);
        return true;
    }

    /// <summary>项首是否字面 ☐/☑ 前缀（与 <see cref="TryAppendLegacyTodo"/> 同一判定）：是则按待办行呈现。</summary>
    private static bool StartsLegacyTodo(ContainerInline? inlines) =>
        inlines?.FirstChild is LiteralInline lit
        && lit.Content.Length > 0
        && TodoCheckBox.IsGlyph(lit.Content.ToString()[0]);

    /// <summary>段落若是 details 占位符（独占一段的单字面量）→ 构建折叠块 Section（正文递归解析）。</summary>
    private static bool TryMakeDetails(ParagraphBlock p, RenderContext ctx, out Section? section)
    {
        section = null;
        if (ctx.DetailsBody == null || ctx.Details.Count == 0) return false;
        var container = p.Inline;
        if (container == null) return false;
        string? text = string.Empty;
        for (var child = container.FirstChild; child != null; child = child.NextSibling)
        {
            if (child is LiteralInline li) text += li.Content.ToString();
            else { text = null; break; }   // 含非字面量（强调 / 链接等）→ 不是占位符
        }
        if (!DetailsBlock.TryGetIndex(text, out var di) || di >= ctx.Details.Count) return false;
        section = DetailsBlock.Render(ctx.Details[di], ctx, ctx.DetailsBody);
        return true;
    }

    /// <summary>把折叠块正文 markdown 解析成 FlowDocument 块（复用同一 Pipeline 与 AppendBlock）。</summary>
    private static List<WBlock> ParseBodyBlocks(string bodyMd, RenderContext ctx)
    {
        var list = new List<WBlock>();
        if (string.IsNullOrWhiteSpace(bodyMd)) return list;
        var scratch = new FlowDocument();
        foreach (var b in Markdown.Parse(bodyMd, Pipeline))
            AppendBlock(b, scratch.Blocks, ctx);
        foreach (var b in new List<WBlock>(scratch.Blocks)) { scratch.Blocks.Remove(b); list.Add(b); }
        return list;
    }

    private static List MakeList(ListBlock list, RenderContext ctx)
    {
        // 任务列表（- [ ] / - [x]）与历史字形项：项首已有矢量勾选框作标记 → 去掉项目符号与缩进，呈现干净的待办行
        bool isTask = false;
        foreach (var it in list)
        {
            if (it is ListItemBlock lib)
                foreach (var child in lib)   // 只看首项的首个块：任务项的首段落第一个内联即 TaskList
                {
                    if (child is ParagraphBlock pb) isTask = pb.Inline?.FirstChild is TaskList || StartsLegacyTodo(pb.Inline);
                    break;
                }
            break;
        }

        var wpfList = new List
        {
            Margin = new Thickness(0, ctx.Compact ? 1 : 2, 0, ctx.Compact ? 2 : 6),
            Padding = isTask ? new Thickness(0) : new Thickness(20, 0, 0, 0),
            Foreground = ctx.FgBrush,
        };
        wpfList.MarkerStyle = isTask ? TextMarkerStyle.None : (list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc);
        wpfList.Tag = new FlowBlockMeta(list.IsOrdered ? "ol" : "ul");   // 回写靠此判有序性（比 MarkerStyle 引用比较稳）
        if (list.IsOrdered && int.TryParse(list.OrderedStart, out var start) && start > 1)
            wpfList.StartIndex = start;

        foreach (var item in list)
        {
            if (item is not ContainerBlock itemContainer) continue;
            var li = new ListItem { Margin = new Thickness(0, ctx.Compact ? 0 : 1, 0, ctx.Compact ? 0 : 1) };
            foreach (var child in itemContainer)
                AppendBlock(child, li.Blocks, ctx);
            wpfList.ListItems.Add(li);
        }
        return wpfList;
    }

    private static Section MakeQuote(QuoteBlock q, RenderContext ctx)
    {
        var section = new Section
        {
            Margin = new Thickness(8, 4, 0, 6),
            Padding = new Thickness(8, 2, 0, 2),
            BorderThickness = new Thickness(3, 0, 0, 0),
            BorderBrush = ctx.AccentBrush ?? Brushes.Gray,
            Foreground = ctx.SecBrush,
            Tag = new FlowBlockMeta("quote"),
        };
        foreach (var child in q)
            AppendBlock(child, section.Blocks, ctx);
        return section;
    }

    private static Paragraph MakeCodeBlock(CodeBlock code, RenderContext ctx)
    {
        var text = code.Lines.ToString();
        var info = code is FencedCodeBlock fenced ? fenced.Info?.ToString()?.Trim() : null;
        var p = new Paragraph(new Run(text))
        {
            FontFamily = new FontFamily(MonospaceFamily),
            FontSize = ctx.FontSize * 0.88,
            Foreground = ctx.FgBrush,
            Background = ctx.CodeBgBrush,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 4, 0, 6),
            Tag = new FlowBlockMeta("code", Info: string.IsNullOrEmpty(info) ? null : info),
        };
        return p;
    }

    /// <summary>mermaid 占位：源码进 Tag，等 <see cref="MermaidRenderEngine"/> 异步填图。</summary>
    private static BlockUIContainer MakeMermaidPlaceholder(FencedCodeBlock fenced, RenderContext ctx)
    {
        var source = fenced.Lines.ToString();
        var placeholder = new TextBlock
        {
            Text = source,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            FontSize = ctx.FontSize * 0.85,
            Foreground = ctx.MutedBrush,
            TextWrapping = TextWrapping.Wrap,
        };
        var container = new BlockUIContainer(placeholder)
        {
            Tag = MermaidTagPrefix + source,
            Margin = new Thickness(0, 4, 0, 6),
        };
        return container;
    }

    private static BlockUIContainer MakeThematicBreak(RenderContext ctx)
    {
        var line = new System.Windows.Shapes.Rectangle
        {
            Height = 1,
            Fill = ctx.BorderBrush ?? Brushes.Gray,
            Opacity = 0.5,
            Margin = new Thickness(0, 6, 0, 6),
        };
        return new BlockUIContainer(line) { Tag = new FlowBlockMeta("hr") };
    }

    private static System.Windows.Documents.Table MakeTable(Markdig.Extensions.Tables.Table table, RenderContext ctx)
    {
        var wpfTable = new System.Windows.Documents.Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 4, 0, 8),
            BorderThickness = new Thickness(1),
            BorderBrush = ctx.BorderBrush ?? Brushes.Gray,
        };
        if (table.ColumnDefinitions.Count > 0)
        {
            for (var i = 0; i < table.ColumnDefinitions.Count; i++)
                wpfTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }

        var group = new TableRowGroup();
        foreach (var row in table)
        {
            if (row is not Markdig.Extensions.Tables.TableRow mdRow) continue;
            var wpfRow = new System.Windows.Documents.TableRow();
            foreach (var cellBlock in mdRow)
            {
                if (cellBlock is not Markdig.Extensions.Tables.TableCell cell) continue;
                var wpfCell = new System.Windows.Documents.TableCell
                {
                    Padding = new Thickness(6, 4, 6, 4),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    BorderBrush = ctx.BorderBrush ?? Brushes.Gray,
                    Foreground = ctx.FgBrush,
                };
                if (mdRow.IsHeader)
                {
                    wpfCell.FontWeight = FontWeights.Bold;
                    wpfCell.Background = ctx.TableHeadBrush ?? Brushes.Transparent;
                }
                foreach (var child in cell)
                    AppendBlock(child, wpfCell.Blocks, ctx);
                wpfRow.Cells.Add(wpfCell);
            }
            group.Rows.Add(wpfRow);
        }
        wpfTable.RowGroups.Add(group);
        return wpfTable;
    }

    /// <summary>HTML 块：原生渲染无浏览器环境，降级为等宽纯文本（安全兜底，不解析/执行标签）。</summary>
    private static Paragraph MakeHtmlFallback(HtmlBlock html, RenderContext ctx)
    {
        return new Paragraph(new Run(html.Lines.ToString()))
        {
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            FontSize = ctx.FontSize * 0.85,
            Foreground = ctx.MutedBrush,
            Background = ctx.CodeBgBrush,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 2, 0, 4),
        };
    }

    // ============================== 行内 ==============================

    private static void AppendInlines(ContainerInline? inlines, InlineCollection target, RenderContext ctx)
    {
        if (inlines == null) return;
        for (var child = inlines.FirstChild; child != null; child = child.NextSibling)
            AppendInline(child, target, ctx);
    }

    private static void AppendInline(MdInline inline, InlineCollection target, RenderContext ctx)
    {
        switch (inline)
        {
            case LiteralInline lit:
            {
                var text = lit.Content.ToString();
                // 任务列表标记后的空格由勾选框的右边距给：Markdig 把 "[x] " 的空格留在字面量里，直渲染会多一格
                if (lit.PreviousSibling is TaskList && text.StartsWith(' ')) text = text.TrimStart(' ');
                if (text.Length > 0) target.Add(new Run(text) { Foreground = ctx.FgBrush });
                break;
            }
            case CodeInline code:
                target.Add(new Run(code.Content)
                {
                    FontFamily = new FontFamily(MonospaceFamily),
                    FontSize = ctx.FontSize * 0.88,
                    Foreground = ctx.FgBrush,
                    Background = ctx.CodeBgBrush,
                });
                break;
            case EmphasisInline em:
                AppendEmphasis(em, target, ctx);
                break;
            case LinkInline link when link.IsImage:
                AppendImage(link, target, ctx);
                break;
            case LinkInline link:
                AppendHyperlink(link, target, ctx);
                break;
            case LineBreakInline br:
                target.Add(new LineBreak());
                break;
            case MathInline math:
            {
                var tex = math.Content.ToString();
                var mathInl = MathFlowRenderer.RenderInline(tex, ctx.FontSize, ctx.FgBrush);
                if (mathInl is InlineUIContainer miuc) miuc.Tag = MathTagPrefix + tex;   // 挂 TeX 供回写还原（增量挂标签，同 FlowBlockMeta）
                target.Add(mathInl ?? MathFlowRenderer.MakeFallbackInline(tex, ctx.FontSize, ctx.MutedBrush));
                break;
            }
            case HtmlInline html:
                target.Add(new Run(html.Tag) { Foreground = ctx.MutedBrush });
                break;
            case AutolinkInline auto:
                target.Add(MakeHyperlink(auto.Url, auto.Url, ctx));
                break;
            case TaskList task:
                // 矢量勾选框（宿主自绘，两态尺寸恒等）；回写靠容器上的 TodoCheckState
                target.Add(TodoCheckBox.Build(task.Checked, ctx));
                break;
            case ContainerInline container:
                AppendInlines(container, target, ctx);
                break;
        }
    }

    private static void AppendEmphasis(EmphasisInline em, InlineCollection target, RenderContext ctx)
    {
        var span = new Span { Foreground = ctx.FgBrush };
        AppendInlines(em, span.Inlines, ctx);

        // delimiter char/count → bold / italic / strikethrough
        var count = em.DelimiterCount;
        if (em.DelimiterChar is '~')
            span.TextDecorations = TextDecorations.Strikethrough;
        else if (count >= 2)
            span.FontWeight = FontWeights.Bold;
        else
            span.FontStyle = FontStyles.Italic;

        target.Add(span);
    }

    private static void AppendHyperlink(LinkInline link, InlineCollection target, RenderContext ctx)
    {
        var url = link.Url ?? "";
        var h = MakeHyperlink(url, null, ctx);
        AppendInlines(link, h.Inlines, ctx);
        target.Add(h);
    }

    private static Hyperlink MakeHyperlink(string url, string? display, RenderContext ctx)
    {
        var h = new Hyperlink
        {
            Foreground = ctx.AccentBrush ?? Brushes.DodgerBlue,
            NavigateUri = TryUri(url),
        };
        h.RequestNavigate += (s, e) => { /* 点击由控制层接管，这里只占位 */ };
        if (display != null) h.Inlines.Add(new Run(display));
        return h;
    }

    private static Uri? TryUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;

    private static void AppendImage(LinkInline link, InlineCollection target, RenderContext ctx)
    {
        var url = link.Url ?? "";
        var alt = link.FirstChild is LiteralInline lit ? lit.Content.ToString() : "";

        // 本地便签图：sd-mdview.local → 反解物理路径
        var localPath = ResolveNoteImagePath(url);
        var img = new Image
        {
            Stretch = Stretch.Uniform,
            MaxWidth = Math.Max(120, ctx.FontSize * 28),
            Margin = new Thickness(0, 2, 0, 2),
        };
        if (localPath != null)
        {
            var src = LoadBitmap(localPath);
            if (src != null) img.Source = src;
            else img = null;
        }
        else if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            // 外链异步加载：失败降级 alt 文本
            img.Source = null;
            _ = LoadExternalImageAsync(url, img);
        }
        else
        {
            img = null;
        }

        if (img != null)
        {
            img.Tag = url;   // canonical markdown url，供 FlowDocumentMarkdownWriter 回写 ![](url)
            target.Add(new InlineUIContainer(img) { BaselineAlignment = BaselineAlignment.Bottom });
        }
        else if (!string.IsNullOrEmpty(alt)) target.Add(new Run(alt) { Foreground = ctx.MutedBrush });
    }

    /// <summary>sd-mdview.local/{note-images|desk-note-images}/… → 本地文件路径（不存在返回 null）。</summary>
    internal static string? ResolveNoteImagePath(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Host, "sd-mdview.local", StringComparison.OrdinalIgnoreCase)) return null;

        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        string kindPrefix;
        NoteImageKind kind;
        if (path.StartsWith("note-images/", StringComparison.OrdinalIgnoreCase))
        {
            kindPrefix = "note-images/";
            kind = NoteImageKind.StickyNote;
        }
        else if (path.StartsWith("desk-note-images/", StringComparison.OrdinalIgnoreCase))
        {
            kindPrefix = "desk-note-images/";
            kind = NoteImageKind.DeskNote;
        }
        else return null;

        var rel = path.Substring(kindPrefix.Length);
        var full = Path.GetFullPath(Path.Combine(NoteImageService.GetImagesRoot(kind), rel));
        var root = Path.GetFullPath(NoteImageService.GetImagesRoot(kind));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        return File.Exists(full) ? full : null;
    }

    private static BitmapImage? LoadBitmap(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static async System.Threading.Tasks.Task LoadExternalImageAsync(string url, Image img)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(url, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            // 宿主已在关闭（Current 为 null）时放弃回填，图片随控件一起销毁
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null) await dispatcher.InvokeAsync(() => img.Source = bmp);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"外链图片加载失败: {ex.Message}");
        }
    }

    // ============================== 工具 ==============================

    private static bool IsMermaid(FencedCodeBlock fenced) =>
        (fenced.Info?.ToString()?.Trim() ?? string.Empty).Equals("mermaid", StringComparison.OrdinalIgnoreCase);
}

/// <summary>渲染主题上下文：进一次 ToFlowDocument 取一次，不缓存（换肤后下一次渲染生效）。</summary>
internal sealed class RenderContext
{
    public double FontSize;
    public SolidColorBrush? FgBrush;
    public SolidColorBrush? SecBrush;
    public SolidColorBrush? MutedBrush;
    public SolidColorBrush? AccentBrush;
    public SolidColorBrush? BorderBrush;
    public SolidColorBrush? CodeBgBrush;
    public SolidColorBrush? TableHeadBrush;

    /// <summary>紧凑排版（宿主自定面，如黄便签编辑器）：块间距收紧（issue #356「行距再近 20%」）。
    /// 仅编辑器路径为 true，#349 只读预览（foregroundKey=null）保持原松散行距。</summary>
    public bool Compact;

    /// <summary>折叠块捕获（<see cref="DetailsBlock.Extract"/> 填）；占位符段落据此还原。</summary>
    public List<DetailsCapture> Details = new();
    /// <summary>把折叠块正文 markdown 转成 FlowDocument 块（渲染器注入，递归解析用）。</summary>
    public Func<string, List<WBlock>>? DetailsBody;

    /// <param name="foregroundKey">宿主自定面的前景资源键（如黄便签 BrushStickyNoteText）；null＝沿用应用主题 BrushTextMain。</param>
    public static RenderContext Create(string? foregroundKey = null)
    {
        // 宿主自定面（foregroundKey 非空，如恒为浅黄的便签）：主/次/弱文字统一取该键，代码底/表头底留空（透明）——
        // 否则拿深色主题的浅色字或深色底盖在浅色宿主面上会看不清（issue #356 白字回归）。
        var custom = foregroundKey != null;
        var fg = Resolve(foregroundKey ?? "BrushTextMain");
        var ctx = new RenderContext
        {
            FontSize = Math.Max(10, Framework.AppSettings.Instance.FS(14)),
            FgBrush = fg,
            SecBrush = custom ? fg : Resolve("BrushTextSec"),
            MutedBrush = custom ? fg : Resolve("BrushTextMuted"),
            AccentBrush = Resolve("BrushAccent"),
            BorderBrush = Resolve("BrushBorder"),
            Compact = custom,   // 宿主自定面（编辑器）走紧凑行距；只读预览不受影响
        };
        if (custom) return ctx;   // 宿主自定面：代码块/表头不铺主题底色，避免浅面深底
        // 代码块/表头底色按底色混出来（与旧 --sd-code-bg / --sd-table-head 同算式）
        var bg = Resolve("BrushInputBG") ?? Brushes.DimGray;
        var fgMix = ctx.FgBrush ?? Brushes.White;
        var isDark = App.FrontendThemeParam == "dark";
        ctx.CodeBgBrush = Mix(bg, fgMix, isDark ? 0.10 : 0.05);
        ctx.TableHeadBrush = Mix(bg, fgMix, isDark ? 0.14 : 0.04);
        return ctx;
    }

    private static SolidColorBrush? Resolve(string key)
    {
        try
        {
            if (Application.Current?.TryFindResource(key) is SolidColorBrush b) return b;
        }
        catch { }
        return null;
    }

    private static SolidColorBrush Mix(SolidColorBrush bg, SolidColorBrush fg, double amount)
    {
        var mixed = Color.FromArgb(
            bg.Color.A,
            (byte)(bg.Color.R + (fg.Color.R - bg.Color.R) * amount),
            (byte)(bg.Color.G + (fg.Color.G - bg.Color.G) * amount),
            (byte)(bg.Color.B + (fg.Color.B - bg.Color.B) * amount));
        return new SolidColorBrush(mixed);
    }
}
