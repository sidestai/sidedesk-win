using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **代码块节点**（#657 批 2）：等宽 + 轻量高亮 + 一键复制。
///
/// <para>agent 界面的工具输出大半是代码/补丁/日志，纯 <c>Markdown</c> 里的代码块只有等宽、
/// 没有着色也没有复制入口——这一枚补上。</para>
///
/// <para><b>高亮是"够用"级的</b>：按 <c>language</c> 走几条正则（注释 / 字符串 / 关键字 / 数字），
/// 覆盖 csharp / javascript / typescript / python / json / bash 这几门；不做完整词法分析——
/// 真要高亮器是另一件事，这里先把 90% 的观感拿到。<c>language</c> 是 <c>choice</c> 白名单，
/// 声明了不支持的取值会被**校验器**（不是渲染期）拒掉。</para>
///
/// <para><b>配色纪律</b>：注释 → <c>text.muted</c>、字符串 → <c>status.success</c>、
/// 关键字/数字 → <c>accent</c>，全部是 tokens.v1.json 的语义名，随换肤跟随。</para>
/// </summary>
public static partial class UiRenderer
{
    /// <summary>各语言的高亮规则（注释 / 字符串 / 关键字 / 数字）。顺序即优先级。</summary>
    private static readonly (string Pattern, string Token)[] CodeRules =
    {
        (@"//[^\n]*|#[^\n]*|/\*[\s\S]*?\*/", "text.muted"),          // 注释（# 只在行首才该算，够用级不区分）
        (@"""[^""\n]*""|'[^'\n]*'", "status.success"),                // 字符串
        (@"\b(?:public|private|protected|internal|class|struct|record|interface|static|void|var|new|return|if|else|elif|for|foreach|while|switch|case|break|continue|using|namespace|import|from|def|async|await|try|catch|finally|throw|true|false|null|None|True|False|and|or|not|in|is)\b", "accent"),
        (@"\b\d+(?:\.\d+)?\b", "accent"),                             // 数字
    };

    private static UIElement RenderCodeBlock(UiNode node, Ctx ctx, string source, string here)
    {
        var language = Prop(node, "language");
        var viewer = new FlowDocumentScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsToolBarVisible = false,
        };
        // 代码文本既进文档也留一份给"复制"按钮（绑定重求值时一起换）
        var current = "";
        ApplyValueSlot(node, "text", ctx, here, v =>
        {
            current = v;
            var doc = new FlowDocument { PagePadding = new Thickness(0) };
            doc.Blocks.Add(CodeParagraph(v, language));
            viewer.Document = doc;
        });

        var copy = new Button { Content = Framework.Lang.T("common.copy") };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(current); }
            catch (Exception ex) { Log($"{here} 复制到剪贴板失败：{ex.Message}"); }
        };

        var stack = new StackPanel();
        stack.Children.Add(copy);
        stack.Children.Add(viewer);
        ApplyCommon(stack, node, ctx, here);
        return stack;
    }

    /// <summary>把代码切成着色 Run（规则外的部分沿用默认前景色）。</summary>
    private static Paragraph CodeParagraph(string code, string language)
    {
        var p = new Paragraph { FontFamily = new System.Windows.Media.FontFamily("Consolas") };
        UiTokens.SetBrush(p, TextElement.ForegroundProperty, "text.main");

        var pattern = string.Join("|", Array.ConvertAll(CodeRules, r => r.Pattern));
        var at = 0;
        foreach (Match m in Regex.Matches(code, pattern))
        {
            if (m.Index > at) p.Inlines.Add(new Run(code[at..m.Index]));
            var token = TokenFor(m.Value);
            var run = new Run(m.Value);
            if (token != null) UiTokens.SetBrush(run, TextElement.ForegroundProperty, token);
            p.Inlines.Add(run);
            at = m.Index + m.Length;
        }
        if (at < code.Length) p.Inlines.Add(new Run(code[at..]));
        return p;
    }

    /// <summary>命中的片段归哪条规则 → 用哪个令牌（按规则顺序取第一条命中的）。</summary>
    private static string? TokenFor(string piece)
    {
        foreach (var (pattern, token) in CodeRules)
            if (Regex.IsMatch(piece, $"^(?:{pattern})$")) return token;
        return null;
    }
}
