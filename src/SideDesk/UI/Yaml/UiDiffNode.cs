using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **Diff 节点**（#657 批 2）：把统一 diff（<c>+</c>/<c>-</c>/<c>@@</c> 那套）逐行着色。
///
/// <para>agent 改文件之后回给人的就是这东西——纯文本贴出来看不出增删，得逐行扫。
/// 行首 <c>+</c> → <c>status.success</c>、<c>-</c> → <c>status.danger</c>、
/// <c>@@</c> 头 → <c>accent</c>、上下文行 → 主文本；<c>+++</c>/<c>---</c> 文件头按上下文处理
/// （它们也是增删号开头，但不是内容行）。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderDiff(UiNode node, Ctx ctx, string source, string here)
    {
        var viewer = new FlowDocumentScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsToolBarVisible = false,
        };
        ApplyValueSlot(node, "text", ctx, here, v =>
        {
            var doc = new FlowDocument { PagePadding = new Thickness(0) };
            doc.Blocks.Add(DiffParagraph(v));
            viewer.Document = doc;
        });
        ApplyCommon(viewer, node, ctx, here);
        return viewer;
    }

    private static Paragraph DiffParagraph(string diff)
    {
        var p = new Paragraph { FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        UiTokens.SetBrush(p, TextElement.ForegroundProperty, "text.main");

        foreach (var raw in diff.Replace("\r\n", "\n").Split('\n'))
        {
            var run = new Run(raw + "\n");
            UiTokens.SetBrush(run, TextElement.ForegroundProperty, TokenForDiffLine(raw));
            p.Inlines.Add(run);
        }
        return p;
    }

    /// <summary>一行 diff 归哪种语义色。<c>+++</c>/<c>---</c> 是文件头，按上下文（不是增删）。</summary>
    internal static string TokenForDiffLine(string line) => line switch
    {
        _ when line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal)
            => "text.muted",
        _ when line.StartsWith("@@", StringComparison.Ordinal) => "accent",
        _ when line.StartsWith("+", StringComparison.Ordinal) => "status.success",
        _ when line.StartsWith("-", StringComparison.Ordinal) => "status.danger",
        _ => "text.muted",
    };
}
