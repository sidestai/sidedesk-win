using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using SideDesk.Controls;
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

        // 关闭搜索 → 还原收起态，且内容不丢 / 不误存为 open
        ed.SearchVisible = false;
        var md = ed.GetMarkdown();
        Assert.Contains("隐藏正文XYZ", md);
        Assert.Contains("<details>", md);
        Assert.DoesNotContain("<details open>", md);
    });
}
