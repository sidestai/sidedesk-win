using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 便签/记事 Markdown 原生渲染契约（#349）：Markdig AST → WPF FlowDocument 的结构钉死。
/// 替代旧 <c>MarkdownServiceTests</c>（HTML 输出形状）——原生渲染不再产出 HTML 字符串，
/// 改为钉 FlowDocument 的块/行内结构与降级约定。
/// </summary>
public class MarkdownFlowRendererTests
{
    private static FlowDocument Doc(string? md) => MarkdownFlowRenderer.ToFlowDocument(md);

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    /// <summary>
    /// UIElement（TextBlock/Rectangle 等）构造函数要求 STA 线程，而 xUnit 默认跑 MTA。
    /// 涉及 <c>BlockUIContainer</c> 的用例整体派发到 STA 线程执行（生产侧调用方是 UI 线程，不受影响）。
    /// </summary>
    private static void RunOnSta(Action body)
    {
        Exception? ex = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { ex = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (ex != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
    }

    [Fact]
    public void 标题_成加粗段落且字号放大()
    {
        var doc = Doc("# 标题\n");
        var p = Assert.IsType<Paragraph>(doc.Blocks.First());
        Assert.True(p.FontWeight == FontWeights.Bold || p.FontWeight == FontWeights.SemiBold);
        Assert.True(p.FontSize > 14);   // 一级标题应比正文基准大
    }

    [Fact]
    public void 表格_成Table且表头行加粗()
    {
        var doc = Doc("| a | b |\n|---|---|\n| 1 | 2 |\n");
        var table = doc.Blocks.OfType<System.Windows.Documents.Table>().First();
        var rows = table.RowGroups.First().Rows;
        Assert.True(rows.Count >= 2);
        var headerCells = rows[0].Cells;
        Assert.All(headerCells, c => Assert.Equal(FontWeights.Bold, c.FontWeight));
    }

    [Fact]
    public void 无序列表_成List且标记为圆点()
    {
        var doc = Doc("- 甲\n- 乙\n");
        var list = doc.Blocks.OfType<List>().First();
        Assert.Equal(TextMarkerStyle.Disc, list.MarkerStyle);
        Assert.Equal(2, list.ListItems.Count);
    }

    [Fact]
    public void 有序列表_保持起始序号()
    {
        var doc = Doc("3. 三\n4. 四\n");
        var list = doc.Blocks.OfType<List>().First();
        Assert.Equal(TextMarkerStyle.Decimal, list.MarkerStyle);
        Assert.Equal(3, list.StartIndex);
    }

    [Fact]
    public void 引用_成左边框Section()
    {
        var doc = Doc("> 引用一行\n");
        var section = doc.Blocks.OfType<Section>().First();
        Assert.Equal(3, section.BorderThickness.Left);
    }

    [Fact]
    public void 普通代码块_成等宽段落()
    {
        var doc = Doc("```csharp\nvar a = 1;\n```\n");
        var p = doc.Blocks.OfType<Paragraph>().First();
        Assert.Contains("Consolas", p.FontFamily.Source);
        Assert.Contains("var a = 1;", ((Run)p.Inlines.First()).Text);
    }

    [Theory]
    [InlineData("mermaid")]
    [InlineData("Mermaid")]
    [InlineData("MERMAID")]
    [InlineData("mermaid ")]
    public void mermaid围栏_成带Tag占位容器(string info)
    {
        RunOnSta(() =>
        {
            var doc = Doc($"```{info}\ngraph TD; A-->B;\n```\n");
            var container = doc.Blocks.OfType<BlockUIContainer>().First();
            var tag = Assert.IsType<string>(container.Tag);
            Assert.StartsWith(MarkdownFlowRenderer.MermaidTagPrefix, tag);
            Assert.Contains("graph TD; A-->B;", tag.Substring(MarkdownFlowRenderer.MermaidTagPrefix.Length));
        });
    }

    [Fact]
    public void mermaid围栏_占位显源码而非空白()
    {
        RunOnSta(() =>
        {
            var doc = Doc("```mermaid\ngraph TD; A-->B;\n```\n");
            var container = doc.Blocks.OfType<BlockUIContainer>().First();
            var placeholder = Assert.IsType<TextBlock>(container.Child);
            Assert.Contains("graph TD;", placeholder.Text);
        });
    }

    [Fact]
    public void 代码块内的美元符号_不被当公式()
    {
        var doc = Doc("```bash\necho $HOME $USER\n```\n");
        var p = doc.Blocks.OfType<Paragraph>().First();
        var text = string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));
        Assert.Contains("$HOME", text);
    }

    [Fact]
    public void 行内代码内的美元符号_不被当公式()
    {
        var doc = Doc("价格是 `$5` 美元");
        var p = doc.Blocks.OfType<Paragraph>().First();
        var codeRun = p.Inlines.OfType<Run>().FirstOrDefault(r => r.FontFamily.Source.Contains("Consolas"));
        Assert.NotNull(codeRun);
        Assert.Equal("$5", codeRun!.Text);
    }

    [Fact]
    public void 本地图片_真实Png渲染且回写保留引用() => RunOnSta(() =>
    {
        var noteId = Guid.NewGuid().ToString("N");
        try
        {
            var md = NoteImageService.SaveImage(NoteImageKind.StickyNote, noteId, Png);
            var doc = Doc(md);
            var container = Assert.IsType<InlineUIContainer>(Assert.IsType<Paragraph>(doc.Blocks.First()).Inlines.FirstInline);
            var image = Assert.IsType<Image>(container.Child);
            Assert.NotNull(image.Source);
            Assert.Equal(md, FlowDocumentMarkdownWriter.Write(doc));
        }
        finally { NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId); }
    });

    [Fact]
    public void 旧版全透明截图_载入时恢复Alpha并显示真实像素() => RunOnSta(() =>
    {
        var noteId = Guid.NewGuid().ToString("N");
        try
        {
            var source = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
                null, new byte[] { 10, 20, 30, 0 }, 4);
            var md = NoteImageService.SaveImage(NoteImageKind.StickyNote, noteId, NoteImageService.EncodePng(source));
            var doc = Doc(md);
            var container = Assert.IsType<InlineUIContainer>(Assert.IsType<Paragraph>(doc.Blocks.First()).Inlines.FirstInline);
            var image = Assert.IsType<Image>(container.Child);
            var pixels = new byte[4];
            Assert.IsAssignableFrom<BitmapSource>(image.Source).CopyPixels(pixels, 4, 0);
            Assert.Equal(new byte[] { 10, 20, 30, 255 }, pixels);
            Assert.Equal(md, FlowDocumentMarkdownWriter.Write(doc));
        }
        finally { NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId); }
    });

    [Fact]
    public void 本地图片缺失_空alt显示可见降级且回写保留引用() => RunOnSta(() =>
    {
        var md = $"![](https://sd-mdview.local/note-images/{Guid.NewGuid():N}/missing.png)";
        var doc = Doc(md);
        var container = Assert.IsType<InlineUIContainer>(Assert.IsType<Paragraph>(doc.Blocks.First()).Inlines.FirstInline);
        var fallback = Assert.IsType<TextBlock>(container.Child);
        Assert.Equal(Framework.Lang.T("market.imageLoadFailed"), fallback.Text);
        Assert.Contains("missing.png", fallback.ToolTip?.ToString());
        Assert.Equal(md, FlowDocumentMarkdownWriter.Write(doc));
    });

    [Theory]
    [InlineData("https://sd-mdview.local/note-images//a.png")]
    [InlineData("https://sd-mdview.local/note-images/../a.png")]
    [InlineData("https://sd-mdview.local/other/a.png")]
    public void 本地图片非法路径_拒绝解析且不留空白Image(string url)
    {
        Assert.Null(MarkdownFlowRenderer.ResolveNoteImagePath(url));
        RunOnSta(() =>
        {
            var doc = Doc($"![]({url})");
            var container = Assert.IsType<InlineUIContainer>(Assert.IsType<Paragraph>(doc.Blocks.First()).Inlines.FirstInline);
            Assert.IsType<TextBlock>(container.Child);
            Assert.Equal($"![]({url})", FlowDocumentMarkdownWriter.Write(doc));
        });
    }

    [Fact]
    public void 本地图片损坏_显示降级且不留空白Image() => RunOnSta(() =>
    {
        var noteId = Guid.NewGuid().ToString("N");
        var dir = Path.Combine(NoteImageService.GetImagesRoot(NoteImageKind.StickyNote), noteId);
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "broken.png"), "not a png");
            var md = $"![](https://sd-mdview.local/note-images/{noteId}/broken.png)";
            var doc = Doc(md);
            var container = Assert.IsType<InlineUIContainer>(Assert.IsType<Paragraph>(doc.Blocks.First()).Inlines.FirstInline);
            Assert.IsType<TextBlock>(container.Child);
            Assert.Equal(md, FlowDocumentMarkdownWriter.Write(doc));
        }
        finally { NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId); }
    });

    [Fact]
    public void 自动链接_成Hyperlink()
    {
        var doc = Doc("见 https://example.com/x 说明");
        var p = doc.Blocks.OfType<Paragraph>().First();
        var link = p.Inlines.OfType<Hyperlink>().First();
        Assert.Equal("https://example.com/x", link.NavigateUri?.ToString());
    }

    [Fact]
    public void 正文HTML标签_降级为可见源码而非隐形()
    {
        // 原生渲染无浏览器环境，HTML 块降级为等宽纯文本（安全兜底，不解析/执行标签）
        var doc = Doc("正常文字\n\n<script>alert(1)</script>\n");
        var allText = string.Join("", doc.Blocks.OfType<Paragraph>()
            .SelectMany(p => p.Inlines.OfType<Run>()).Select(r => r.Text));
        Assert.Contains("<script>", allText);
    }

    [Fact]
    public void 分割线_成BlockUIContainer()
    {
        RunOnSta(() =>
        {
            var doc = Doc("前\n\n---\n\n后\n");
            Assert.Contains(doc.Blocks, b => b is BlockUIContainer);
        });
    }

    [Fact]
    public void 任务列表_成矢量勾选框()
    {
        RunOnSta(() =>
        {
            var doc = Doc("- [x] 做完\n- [ ] 没做\n");
            var list = doc.Blocks.OfType<List>().First();
            var paras = list.ListItems.Select(li => li.Blocks.OfType<Paragraph>().First()).ToList();

            // 勾选态挂在容器上（不再用 ☐/☑ 字形：两态度量不一致）
            var states = paras.Select(p => Assert.IsType<InlineUIContainer>(p.Inlines.FirstInline).Tag)
                .Cast<TodoCheckState>().ToList();
            Assert.True(states[0].Checked);
            Assert.False(states[1].Checked);

            var texts = paras.SelectMany(p => p.Inlines.OfType<Run>()).Select(r => r.Text).ToList();
            Assert.Equal(new[] { "做完", "没做" }, texts);   // 标记后的空格交给勾选框右边距，不进正文
        });
    }

    [Fact]
    public void 历史字形项_归一成矢量勾选框()
    {
        RunOnSta(() =>
        {
            // 早期缺陷把 "- [ ] x" 写成了 "- ☐x"（字形混进正文、任务标记丢失）：载入时应自愈成可点勾选框
            var doc = Doc("- ☐111\n- ☑ 做完\n");
            var list = doc.Blocks.OfType<List>().First();
            Assert.Equal(TextMarkerStyle.None, list.MarkerStyle);   // 按待办行呈现：无项目符号
            Assert.Equal(new Thickness(0), list.Padding);

            var paras = list.ListItems.Select(li => li.Blocks.OfType<Paragraph>().First()).ToList();
            var states = paras.Select(p => Assert.IsType<InlineUIContainer>(p.Inlines.FirstInline).Tag)
                .Cast<TodoCheckState>().ToList();
            Assert.False(states[0].Checked);
            Assert.True(states[1].Checked);

            var texts = paras.SelectMany(p => p.Inlines.OfType<Run>()).Select(r => r.Text).ToList();
            Assert.Equal(new[] { "111", "做完" }, texts);             // 字形与其后空格都不进正文
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n  ")]
    public void 空输入_返回空文档不抛(string? markdown)
    {
        var doc = Doc(markdown);
        Assert.Empty(doc.Blocks);
    }

    [Fact]
    public void 输出不含硬编码中文文案()
    {
        RunOnSta(() =>
        {
            // 渲染产物里只应出现用户自己的内容：任何新增的固定文案（如"复制""加载中"）都不该混进 FlowDocument
            var doc = Doc("```mermaid\ngraph TD; A-->B;\n```\n\n| a |\n|---|\n| 1 |\n");
            var allText = string.Join("", doc.Blocks.OfType<BlockUIContainer>()
                .Select(b => (b.Child as TextBlock)?.Text ?? "")
                .Concat(doc.Blocks.OfType<System.Windows.Documents.Table>()
                    .SelectMany(t => t.RowGroups.SelectMany(g => g.Rows.SelectMany(r => r.Cells.SelectMany(c => c.Blocks.OfType<Paragraph>()))))
                    .SelectMany(p => p.Inlines.OfType<Run>()).Select(r => r.Text)));
            foreach (var banned in new[] { "复制", "加载中", "渲染失败", "预览" })
                Assert.DoesNotContain(banned, allText);
        });
    }

    [Fact]
    public void 折叠块_成带DetailsState的Section()
    {
        RunOnSta(() =>
        {
            var doc = Doc("<details>\n<summary>标题</summary>\n\n正文一行\n\n</details>\n");
            var section = doc.Blocks.OfType<Section>().First();
            var state = Assert.IsType<DetailsState>(section.Tag);
            Assert.False(state.Open);                       // 无 open 属性 → 折叠态
            Assert.NotNull(state.Summary);
            Assert.NotEmpty(state.Hidden);                  // 折叠：正文暂存 Hidden（不在可视树）
            Assert.Equal(0, section.BorderThickness.Left);  // 折叠态：不画左侧竖线也不占边框位
            Assert.Equal(0, section.Padding.Left);          // 摘要行与普通段落左对齐

            var openDoc = Doc("<details open>\n<summary>标题</summary>\n\n正文一行\n\n</details>\n");
            var openSection = openDoc.Blocks.OfType<Section>().First();
            Assert.Equal(2, openSection.BorderThickness.Left);   // 展开态：左边框 2（区别于引用块的 3）
            Assert.Equal(6, openSection.Padding.Left);           // 竖线与正文的间距
        });
    }

    [Fact]
    public void 折叠块open_正文进Section而非Hidden()
    {
        RunOnSta(() =>
        {
            var doc = Doc("<details open>\n<summary>S</summary>\n\nbody\n\n</details>\n");
            var section = doc.Blocks.OfType<Section>().First();
            var state = (DetailsState)section.Tag;
            Assert.True(state.Open);
            Assert.Empty(state.Hidden);                     // 展开：正文在 Section.Blocks
            Assert.True(section.Blocks.Count >= 2);         // 摘要段 + 正文段
        });
    }
}
