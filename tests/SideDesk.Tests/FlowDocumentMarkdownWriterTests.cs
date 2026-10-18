using System;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 便签原生回写侧（去 WebView）：钉住 <see cref="MarkdownFlowRenderer"/> → <see cref="FlowDocumentMarkdownWriter"/>
/// 的**往返稳定性**（markdown → FlowDocument → markdown ≈ 原文），以及富文本溢出属性（颜色/字号/下划线）被归一化丢弃。
/// 存储仍是 Markdown，故往返一致 = 存盘不漂移。FlowDocument 线程亲和，渲染 + 回写 + 断言都在同一 STA 线程体内完成。
/// </summary>
public class FlowDocumentMarkdownWriterTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    /// <summary>markdown → Render → Write，全程在 STA 线程内。</summary>
    private static string RoundTrip(string md)
    {
        string result = string.Empty;
        Sta(() =>
        {
            var doc = MarkdownFlowRenderer.ToFlowDocument(md);
            result = FlowDocumentMarkdownWriter.Write(doc);
        });
        return result;
    }

    [Theory]
    // 内联样式
    [InlineData("**bold**", "**bold**")]
    [InlineData("*it*", "*it*")]
    [InlineData("~~gone~~", "~~gone~~")]
    [InlineData("`code`", "`code`")]
    [InlineData("[t](https://e.com/x)", "[t](https://e.com/x)")]
    // 标题（粗体是段落级，不得被 Run 继承污染成 "# **T**"）
    [InlineData("# Title", "# Title")]
    [InlineData("### H3", "### H3")]
    // 引用（斜体是段落级，不得污染成 "> *q*"）
    [InlineData("> quoted", "> quoted")]
    // 列表
    [InlineData("- a\n- b", "- a\n- b")]
    [InlineData("1. a\n2. b", "1. a\n2. b")]
    // 代码块 / 分割线
    [InlineData("```csharp\nvar a = 1;\n```", "```csharp\nvar a = 1;\n```")]
    [InlineData("---", "---")]
    // 图片 / 行内数学降级
    [InlineData("![](https://sd-mdview.local/note-images/n1/a.png)", "![](https://sd-mdview.local/note-images/n1/a.png)")]
    [InlineData("$E = mc^2$", "$E = mc^2$")]
    // 表格
    [InlineData("| a | b |\n| --- | --- |\n| 1 | 2 |", "| a | b |\n| --- | --- |\n| 1 | 2 |")]
    // 多块
    [InlineData("# T\n\ntext", "# T\n\ntext")]
    public void 子集往返_稳定还原(string input, string expected)
    {
        Assert.Equal(expected, RoundTrip(input));
    }

    [Fact]
    public void 任务列表往返_保留勾选状态()
    {
        var md = RoundTrip("- [x] done\n- [ ] todo");
        Assert.Contains("- [x]", md);
        Assert.Contains("- [ ]", md);
        Assert.Contains("done", md);
        Assert.Contains("todo", md);
    }

    [Fact]
    public void 富文本溢出属性_归一化丢弃()
    {
        Sta(() =>
        {
            // 用户在 RichTextBox 里手动染色/放大/下划线：Markdown 子集表达不了，回写必须丢弃这些、只留文本
            var doc = new FlowDocument();
            var p = new Paragraph();
            var run = new Run("hi") { Foreground = Brushes.Red, FontSize = 30 };
            p.Inlines.Add(new Underline(run));
            doc.Blocks.Add(p);
            Assert.Equal("hi", FlowDocumentMarkdownWriter.Write(doc));
        });
    }

    [Fact]
    public void 加粗内的染色_保留加粗丢弃颜色()
    {
        Sta(() =>
        {
            var doc = new FlowDocument();
            var p = new Paragraph();
            p.Inlines.Add(new Run("x") { FontWeight = FontWeights.Bold, Foreground = Brushes.Blue });
            doc.Blocks.Add(p);
            Assert.Equal("**x**", FlowDocumentMarkdownWriter.Write(doc));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void 空文档_回写空串(string? md)
    {
        Assert.Equal(string.Empty, RoundTrip(md ?? string.Empty));
    }

    [Fact]
    public void null文档_回写空串不抛()
    {
        string result = "x";
        Sta(() => result = FlowDocumentMarkdownWriter.Write(null));
        Assert.Equal(string.Empty, result);
    }

    [Fact]
    public void 折叠块往返_details结构精确稳定()
    {
        // 存储仍是 Markdown：折叠块 markdown → FlowDocument → markdown 零漂移
        const string input = "<details>\n<summary>S</summary>\n\nbody\n\n</details>";
        Assert.Equal(input, RoundTrip(input));
    }

    [Fact]
    public void 折叠块往返_open与列表正文保留且幂等()
    {
        const string input = "<details open>\n<summary>S</summary>\n\n- a\n- b\n\n</details>";
        var once = RoundTrip(input);
        Assert.Contains("<details open>", once);
        Assert.Contains("<summary>S</summary>", once);
        Assert.Contains("- a", once);
        Assert.Contains("- b", once);
        Assert.Contains("</details>", once);
        Assert.Equal(once, RoundTrip(once));   // 二次往返不漂移（存盘稳定）
    }
}
