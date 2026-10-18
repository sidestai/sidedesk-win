using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **ANSI 文本节点**（#657 批 2）：把带 SGR 转义（<c>\x1b[31m</c> 这类）的终端输出渲染成着色文本。
///
/// <para>agent 界面里跑出来的命令输出、日志、构建结果大半带 ANSI 色码；直接当纯文本渲染会露出
/// <c>^[[31m</c> 这种垃圾，或者整片丢色。</para>
///
/// <para><b>配色纪律（也是 v1 的诚实边界）</b>：ANSI 的 16 色没有一一对应的语义令牌——
/// 宿主令牌是**皮肤语义**（text.main/muted/secondary、accent、status.success/danger），
/// 所以这里做**语义归并**：红→danger、绿→success、其余强调色→accent、灰/黑→muted、白→主文本。
/// 结果是"能看出哪儿红哪儿绿"，而不是"像素级复刻终端主题"。</para>
/// </summary>
public static partial class UiRenderer
{
    /// <summary>SGR 参数 → 语义令牌（未列出的参数归并到强调色）。</summary>
    internal static string TokenForSgr(int code) => code switch
    {
        30 or 90 or 2 => "text.muted",     // 黑 / 亮黑 / 暗
        31 or 91 => "status.danger",       // 红
        32 or 92 => "status.success",      // 绿
        37 or 97 => "text.main",           // 白 / 亮白
        1 => "accent",                     // 粗体
        _ => "accent",                     // 黄/蓝/紫/青 等：宿主没有对应语义，归并到强调色
    };

    private static UIElement RenderAnsiText(UiNode node, Ctx ctx, string source, string here)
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
            doc.Blocks.Add(AnsiParagraph(v));
            viewer.Document = doc;
        });
        ApplyCommon(viewer, node, ctx, here);
        return viewer;
    }

    /// <summary>把 SGR 序列解析成着色 Run；重置（<c>0</c>）回到主文本色。</summary>
    private static Paragraph AnsiParagraph(string text)
    {
        var p = new Paragraph { FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        UiTokens.SetBrush(p, TextElement.ForegroundProperty, "text.main");

        var token = "text.main";
        var at = 0;
        foreach (Match m in Regex.Matches(text, "\u001b\\[([0-9;]*)m"))
        {
            if (m.Index > at) p.Inlines.Add(Run(text[at..m.Index], token));
            foreach (var part in m.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(part, out var code)) continue;
                token = code == 0 ? "text.main" : TokenForSgr(code);
            }
            at = m.Index + m.Length;
        }
        if (at < text.Length) p.Inlines.Add(Run(text[at..], token));
        return p;
    }

    private static Run Run(string text, string token)
    {
        var run = new Run(text);
        UiTokens.SetBrush(run, TextElement.ForegroundProperty, token);
        return run;
    }
}
