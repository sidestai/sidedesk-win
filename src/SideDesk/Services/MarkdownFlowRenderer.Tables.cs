using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig.Syntax;

namespace SideDesk.Services;

/// <summary>
/// <see cref="MarkdownFlowRenderer"/> 的代码/表格类块分片：代码块、mermaid 占位、分割线、表格、HTML 兜底。
/// 拆 partial 仅为控制单文件体量（UI 解耦门禁：基线文件只减不增），与主分片同一静态类。
/// </summary>
public static partial class MarkdownFlowRenderer
{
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

    private static bool IsMermaid(FencedCodeBlock fenced) =>
        (fenced.Info?.ToString()?.Trim() ?? string.Empty).Equals("mermaid", StringComparison.OrdinalIgnoreCase);
}
