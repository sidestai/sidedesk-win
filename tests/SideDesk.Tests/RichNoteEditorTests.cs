using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 便签原生编辑面 <see cref="RichNoteEditor"/>（去 WebView）：钉住 Load/GetMarkdown 往返、IsEmpty、PlainText、
/// 图片引用保留。控件内部是 RichTextBox+FlowDocument，有线程亲和性 → 建控件 + 交互 + 断言都在同一 STA 线程体内。
/// 图片的落盘 / 剪贴板路径依赖真实文件与 Clipboard，不在单测覆盖（走手工验证）。
/// </summary>
public class RichNoteEditorTests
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

    private static RichNoteEditor NewEditor() => new("BrushTextMain", "BrushInputBG");

    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static object? GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void 空白加载_IsEmpty为真(string? md) => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load(md, "n1");
        Assert.True(ed.IsEmpty);
        Assert.Equal(string.Empty, ed.GetMarkdown());
    });

    [Fact]
    public void 加载粗体_回写往返一致() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("**b**", "n1");
        Assert.False(ed.IsEmpty);
        Assert.Equal("**b**", ed.GetMarkdown());
    });

    [Fact]
    public void 加载标题与列表_回写往返一致() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("# T\n\n- a\n- b", "n1");
        Assert.Equal("# T\n\n- a\n- b", ed.GetMarkdown());
    });

    [Fact]
    public void PlainText_去Markdown标记() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("# 标题\n\n正文一段", "n1");
        var pt = ed.PlainText;
        Assert.Contains("标题", pt);
        Assert.Contains("正文一段", pt);
        Assert.DoesNotContain("#", pt);
    });

    [Fact]
    public void 加载含图片引用_往返保留url() => Sta(() =>
    {
        const string url = "https://sd-mdview.local/note-images/n1/a.png";
        var ed = NewEditor();
        ed.Load($"看图 ![]({url})", "n1");
        Assert.Contains(url, ed.GetMarkdown());
        Assert.False(ed.IsEmpty);   // 图片让便签非空（即便无文字）
    });

    [Fact]
    public void 粘贴Png_立即显示真实图片且回写保留引用() => Sta(() =>
    {
        var noteId = Guid.NewGuid().ToString("N");
        try
        {
            var ed = NewEditor();
            ed.Load("", noteId);
            Invoke(ed, "InsertImageFromBytes", Png);
            var rtb = (System.Windows.Controls.RichTextBox)GetField(ed, "_rtb")!;
            var paragraph = Assert.IsType<System.Windows.Documents.Paragraph>(rtb.Document.Blocks.FirstBlock);
            var container = paragraph.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().First();
            var image = Assert.IsType<System.Windows.Controls.Image>(container.Child);
            Assert.NotNull(image.Source);
            Assert.Contains($"note-images/{noteId}/", ed.GetMarkdown());
        }
        finally { NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId); }
    });

    [Fact]
    public void 粘贴图片解码失败_显示可见降级且保留引用() => Sta(() =>
    {
        var noteId = Guid.NewGuid().ToString("N");
        try
        {
            var ed = NewEditor();
            ed.Load("", noteId);
            Invoke(ed, "InsertImageFromBytes", new byte[] { 1, 2, 3 });
            var rtb = (System.Windows.Controls.RichTextBox)GetField(ed, "_rtb")!;
            var paragraph = Assert.IsType<System.Windows.Documents.Paragraph>(rtb.Document.Blocks.FirstBlock);
            var container = paragraph.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().First();
            var fallback = Assert.IsType<System.Windows.Controls.TextBlock>(container.Child);
            Assert.Equal(Framework.Lang.T("market.imageLoadFailed"), fallback.Text);
            Assert.Contains($"note-images/{noteId}/", ed.GetMarkdown());
        }
        finally { NoteImageService.DeleteNoteImages(NoteImageKind.StickyNote, noteId); }
    });

    [Fact]
    public void 加载折叠块_回写往返保留details() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("<details>\n<summary>标题</summary>\n\n正文\n\n</details>", "n1");
        var md = ed.GetMarkdown();
        Assert.Contains("<details>", md);
        Assert.Contains("<summary>标题</summary>", md);
        Assert.Contains("正文", md);
        Assert.Contains("</details>", md);
        Assert.False(ed.IsEmpty);   // 折叠块让便签非空
    });

    [Fact]
    public void 折叠块多轮加载回写_内容不增殖() => Sta(() =>
    {
        // 模拟「反复开窗」：Load → GetMarkdown → 再 Load → …，折叠块正文不应逐轮复制
        foreach (var seed in new[]
        {
            "<details>\n<summary>S</summary>\n\nB1\n\nB2\n\n</details>",
            "<details open>\n<summary>S</summary>\n\nB1\n\nB2\n\n</details>",
        })
        {
            var md = seed;
            var ed = NewEditor();
            for (int i = 0; i < 3; i++)
            {
                ed.Load(md, "n1");
                var next = ed.GetMarkdown();
                Assert.Equal(md, next);   // 往返稳定：不增殖不丢失
                md = next;
            }
            Assert.Equal(1, CountOccurrences(md, "B1"));   // 正文只应出现一份
        }
    });

    private static int CountOccurrences(string hay, string needle)
    {
        int n = 0, i = 0;
        while ((i = hay.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    [Fact]
    public void 折叠块脏状态自愈_正文不重复不丢失() => Sta(() =>
    {
        // 历史脏状态：同一批正文块残留在 Section 与 Hidden 两处（曾致逐次复制/丢失）→ 回写去重 + Toggle 自愈
        var ed = NewEditor();
        ed.Load("<details>\n<summary>S</summary>\n\nB1\n\n</details>", "n1");
        var rtb = (System.Windows.Controls.RichTextBox)GetField(ed, "_rtb")!;
        var sec = FindSec(rtb.Document.Blocks)!;
        var state = (SideDesk.Services.DetailsState)sec.Tag!;
        SideDesk.Services.DetailsBlock.Toggle(sec);   // 展开：正文入 Section
        var bodyBlocks = new System.Collections.Generic.List<System.Windows.Documents.Block>();
        foreach (var b in sec.Blocks) if (!ReferenceEquals(b, state.Summary)) bodyBlocks.Add(b);
        foreach (var b in bodyBlocks) state.Hidden.Add(b);   // 人为制造「两处同持」脏状态
        Assert.Equal(1, CountOccurrences(ed.GetMarkdown(), "B1"));   // 回写按引用去重：仍一份
        SideDesk.Services.DetailsBlock.Toggle(sec);   // 收起：自愈为 Hidden 单份
        Assert.Equal(1, CountOccurrences(ed.GetMarkdown(), "B1"));
        SideDesk.Services.DetailsBlock.Toggle(sec);   // 再展开：Section 单份
        Assert.Equal(1, CountOccurrences(ed.GetMarkdown(), "B1"));
    });

    private static System.Windows.Documents.Section? FindSec(System.Windows.Documents.BlockCollection blocks)
    {
        foreach (var b in blocks)
        {
            if (b is System.Windows.Documents.Section sec && sec.Tag is SideDesk.Services.DetailsState) return sec;
            if (b is System.Windows.Documents.Section gs) { var r = FindSec(gs.Blocks); if (r != null) return r; }
        }
        return null;
    }

    [Fact]
    public void 搜索命中折叠块内文本_自动展开并在关闭后还原() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("<details>\n<summary>标题</summary>\n\n隐藏正文XYZ\n\n</details>", "n1");
        // 基线：收起态也能往返出隐藏正文（正文存于 DetailsState.Hidden）
        Assert.Contains("隐藏正文XYZ", ed.GetMarkdown());

        // 触发搜索：_searchInput.Text 变更 → RunSearch → 展开全部折叠块
        var input = GetField(ed, "_searchInput") as TextBox;
        Assert.NotNull(input);
        input!.Text = "XYZ";

        // 命中收起态折叠块内的文本（原本已摘出可视树、扫不到）
        var matches = GetField(ed, "_matches") as IList;
        Assert.NotNull(matches);
        Assert.Single(matches!);

        // 命中所在的折叠块已被搜索展开（记入 _searchExpanded 供还原）
        var expanded = GetField(ed, "_searchExpanded") as IList;
        Assert.NotNull(expanded);
        Assert.Single(expanded!);

        // 命中项高亮已施加（_highlighted 与命中同数）
        var highlighted = GetField(ed, "_highlighted") as IList;
        Assert.NotNull(highlighted);
        Assert.Single(highlighted!);

        // 关闭搜索 → 还原收起态，且内容不丢 / 不误存为 open；高亮清除
        ed.SearchVisible = false;
        Assert.Empty((System.Collections.IEnumerable)GetField(ed, "_highlighted")!);
        var md = ed.GetMarkdown();
        Assert.Contains("隐藏正文XYZ", md);
        Assert.Contains("<details>", md);
        Assert.DoesNotContain("<details open>", md);
    });

    // ------------------------------------------------------------------
    // 待办项（工具条插入 + 点击矢量勾选框切换完成态）
    // ------------------------------------------------------------------
    private static void Invoke(object target, string name, params object?[] args)
    {
        var m = target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(m);
        m!.Invoke(target, args);
    }

    /// <summary>递归找到首个待办勾选框的状态（宿主自绘矢量，挂在 InlineUIContainer.Tag 上）。</summary>
    private static TodoCheckState? FindTodoState(System.Windows.Documents.BlockCollection blocks)
    {
        foreach (var b in blocks)
        {
            switch (b)
            {
                case System.Windows.Documents.Paragraph p:
                    foreach (var i in p.Inlines)
                        if (i is System.Windows.Documents.InlineUIContainer { Tag: TodoCheckState st }) return st;
                    break;
                case System.Windows.Documents.List l:
                    foreach (var li in l.ListItems) { var res = FindTodoState(li.Blocks); if (res != null) return res; }
                    break;
                case System.Windows.Documents.Section s:
                { var res = FindTodoState(s.Blocks); if (res != null) return res; }
                    break;
            }
        }
        return null;
    }

    [Fact]
    public void 插入待办项_回写为任务列表() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("正文", "n1");
        Invoke(ed, "InsertTodoItem");
        var md = ed.GetMarkdown();
        Assert.Contains("正文", md);
        Assert.Contains("- [ ]", md);                       // 空待办回写成任务列表项（而非普通段落）
        Assert.DoesNotContain("- [ ] \n", md);              // 空待办不留行尾空格
        Assert.DoesNotContain("\u2610", md);                 // 也不再往文档里写字形
    });

    [Fact]
    public void 点击勾选框_整行加撤删除线() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("- [ ] abc", "n1");
        var rtb = (RichTextBox)GetField(ed, "_rtb")!;

        var state = FindTodoState(rtb.Document.Blocks);
        Assert.NotNull(state);
        TodoCheckBox.Toggle(state!);                        // 勾选：框内出勾 + 整行删除线
        Assert.True(state!.Checked);
        Assert.Equal("- [x] ~~abc~~", ed.GetMarkdown());

        TodoCheckBox.Toggle(state);                         // 再点：取消完成态与删除线
        Assert.False(state.Checked);
        Assert.Equal("- [ ] abc", ed.GetMarkdown());
    });

    [Fact]
    public void 已完成待办_载入回写往返一致() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("- [x] ~~abc~~", "n1");
        Assert.Equal("- [x] ~~abc~~", ed.GetMarkdown());
    });

    [Fact]
    public void 历史字形待办_载入即自愈为任务列表() => Sta(() =>
    {
        // 真实旧数据（早期缺陷产物：字形混进正文、标记丢失）：载入归一成可点勾选框，回写就是真任务列表
        var ed = NewEditor();
        ed.Load("- ☐1111111111111", "n1");
        Assert.Equal("- [ ] 1111111111111", ed.GetMarkdown());
    });

    [Fact]
    public void 勾选框_两态尺寸一致() => Sta(() =>
    {
        // 改用矢量的理由：字形 ☐/☑ 落在不同字体回退上、度量不一致（未选偏小、已选偏大）
        var off = TodoCheckBox.Build(isChecked: false, ctx: null);
        var on = TodoCheckBox.Build(isChecked: true, ctx: null);
        var pOff = Assert.IsType<System.Windows.Shapes.Path>(off.Child);
        var pOn = Assert.IsType<System.Windows.Shapes.Path>(on.Child);

        Assert.Equal(pOff.Width, pOn.Width);                // 两态同尺寸
        Assert.Equal(pOff.Height, pOn.Height);
        Assert.Equal(pOff.Margin, pOn.Margin);              // 与正文的间距也一致
        Assert.Equal(pOff.StrokeThickness, pOn.StrokeThickness);
        Assert.Equal(System.Windows.Media.Brushes.Transparent, pOff.Fill);   // 必须透明而非 null：Shape 无 Fill 时空心处不参与命中测试 → 点击无反应
        Assert.NotEqual(pOff.Data!.ToString(), pOn.Data!.ToString());   // 但几何不同：空框 vs 框 + 勾
    });

    // ------------------------------------------------------------------
    // 工具按钮可用性 / 空选区折叠
    // ------------------------------------------------------------------

    [Fact]
    public void 工具按钮_无选区也恒可用() => Sta(() =>
    {
        // WPF 禁用元素不触发 MouseEnter/悬停态：恒可用才能保证四个按钮悬停浮动反馈一致
        var ed = NewEditor();
        ed.Load("正文", "n1");
        Assert.True((GetField(ed, "_boldBtn") as Button)?.IsEnabled);
        Assert.True((GetField(ed, "_collapseBtn") as Button)?.IsEnabled);
        Assert.True((GetField(ed, "_todoBtn") as Button)?.IsEnabled);
        Assert.True((GetField(ed, "_imageBtn") as Button)?.IsEnabled);
    });

    [Fact]
    public void 空选区折叠_收光标所在当前块() => Sta(() =>
    {
        var ed = NewEditor();
        ed.Load("甲\n\n乙", "n1");
        var rtb = GetField(ed, "_rtb") as RichTextBox;
        Assert.NotNull(rtb);
        rtb!.CaretPosition = rtb.Document.Blocks.FirstBlock.ContentStart;   // 光标置于首段且无选区
        Invoke(ed, "MakeCollapseBlock");
        var md = ed.GetMarkdown();
        Assert.Contains("<summary>甲</summary>", md);   // 当前段被收成折叠块摘要
        Assert.Contains("乙", md);                       // 其余段不受影响
    });

    [Fact]
    public void 选区全粗_一次切换即取消() => Sta(() =>
    {
        // **abc** 的粗来自祖先 Span 的 FontWeight（Run 无局部值）：旧判定走 Selection.GetPropertyValue
        // 只认局部值 → 误判「非粗」先施加一次（用户点两下才取消）。现逐 run 取生效值，一次点击即取消且回写不留 **
        var ed = NewEditor();
        ed.Load("**abc** def", "n1");
        var rtb = (RichTextBox)GetField(ed, "_rtb")!;
        var para = (System.Windows.Documents.Paragraph)rtb.Document.Blocks.FirstBlock;
        var span = Assert.IsType<System.Windows.Documents.Span>(para.Inlines.FirstInline);
        rtb.Selection.Select(span.ContentStart, span.ContentEnd);   // 恰选粗体区间

        Invoke(ed, "ToggleBold");
        Assert.Equal("abc def", ed.GetMarkdown());                  // 一次取消粗体，回写不带 **

        Invoke(ed, "ToggleBold");
        Assert.Equal("**abc** def", ed.GetMarkdown());              // 再点施加回粗体（全非粗 → 施加）
    });
}
