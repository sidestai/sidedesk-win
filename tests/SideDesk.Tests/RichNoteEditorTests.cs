using System;
using System.Threading;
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
}
