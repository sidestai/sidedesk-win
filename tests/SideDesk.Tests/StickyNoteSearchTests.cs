using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 便签搜索纯函数（#155）：过滤语义与命中分段。UI 层（StickyNoteSearchBox / 列表）不测——
/// 值得钉的是"什么算命中""怎么切段"，这两件事错了 UI 画得再好也是错的。
/// </summary>
public class StickyNoteSearchTests
{
    private static StickyNote Note(string content) => new() { Content = content };

    [Fact]
    public void 空关键词_视为不过滤()
    {
        Assert.Null(StickyNoteSearch.Normalize(""));
        Assert.Null(StickyNoteSearch.Normalize("   "));
        Assert.Null(StickyNoteSearch.Normalize(null));
        Assert.Equal("abc", StickyNoteSearch.Normalize("  abc  "));

        var note = Note("任意内容");
        Assert.True(StickyNoteSearch.Matches(note, null));
        Assert.True(StickyNoteSearch.Matches(note, ""));
    }

    [Fact]
    public void 命中判定_大小写不敏感且看全文()
    {
        var note = Note("第一行是标题\n第二行有 DeepSeek 关键词");
        Assert.True(StickyNoteSearch.Matches(note, "deepseek"));   // 大小写不敏感
        Assert.True(StickyNoteSearch.Matches(note, "标题"));        // 标题（首行）也算
        Assert.True(StickyNoteSearch.Matches(note, "关键词"));      // 正文也算
        Assert.False(StickyNoteSearch.Matches(note, "没有这个词"));
    }

    [Fact]
    public void 过滤_保留传入顺序而不是按更新时间重排()
    {
        var notes = new List<StickyNote>
        {
            Note("apple 一"), Note("banana 二"), Note("apple 三"), Note("空"),
        };
        var hit = StickyNoteSearch.Filter(notes, "apple");

        Assert.Equal(2, hit.Count);
        Assert.Equal("apple 一", hit[0].Content);
        Assert.Equal("apple 三", hit[1].Content);   // 原顺序（重排是调用方的事）
    }

    [Fact]
    public void 过滤_空关键词返回全量()
    {
        var notes = new List<StickyNote> { Note("a"), Note("b") };
        Assert.Equal(2, StickyNoteSearch.Filter(notes, null).Count);
        Assert.Equal(2, StickyNoteSearch.Filter(notes, "  ").Count);
    }

    [Fact]
    public void 空便签_只在无关键词时命中()
    {
        var empty = Note("");
        Assert.True(StickyNoteSearch.Matches(empty, null));
        Assert.False(StickyNoteSearch.Matches(empty, "x"));
    }

    [Fact]
    public void 分段_无关键词时是整段()
    {
        var segs = StickyNoteSearch.Segments("整段文字", null);
        Assert.Single(segs);
        Assert.Equal("整段文字", segs[0].Text);
        Assert.False(segs[0].IsHit);
    }

    [Fact]
    public void 分段_命中与未命中交替且拼回原文()
    {
        var segs = StickyNoteSearch.Segments("abcXdefXghi", "X");
        Assert.Equal(new[] { "abc", "X", "def", "X", "ghi" }, segs.Select(s => s.Text));
        Assert.Equal(new[] { false, true, false, true, false }, segs.Select(s => s.IsHit));
        Assert.Equal("abcXdefXghi", string.Concat(segs.Select(s => s.Text)));   // 切段不丢字符
    }

    [Fact]
    public void 分段_相邻命中不合并()
    {
        var segs = StickyNoteSearch.Segments("aabb", "b");
        Assert.Equal(new[] { "aa", "b", "b" }, segs.Select(s => s.Text));
        Assert.Equal(new[] { false, true, true }, segs.Select(s => s.IsHit));
    }

    [Fact]
    public void 分段_关键词在首尾()
    {
        Assert.Equal(new[] { true, false }, StickyNoteSearch.Segments("abc", "a").Select(s => s.IsHit));
        Assert.Equal(new[] { false, true }, StickyNoteSearch.Segments("abc", "c").Select(s => s.IsHit));
        Assert.Single(StickyNoteSearch.Segments("abc", "abc"));
        Assert.True(StickyNoteSearch.Segments("abc", "abc")[0].IsHit);
    }

    [Fact]
    public void 分段_空文本不炸()
    {
        Assert.Single(StickyNoteSearch.Segments("", "x"));
        Assert.Equal("", StickyNoteSearch.Segments("", "x")[0].Text);
        Assert.Equal("", StickyNoteSearch.Segments(null, "x")[0].Text);
    }
}
