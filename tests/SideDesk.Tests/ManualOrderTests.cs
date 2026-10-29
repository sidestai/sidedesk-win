using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 手工序与派生序的共存规则（#845）：没拖过时一切照旧（派生序），拖过之后手工序接管，
/// 未标号的新项按各卡既有口径落头或落尾。
/// </summary>
public class ManualOrderTests
{
    private sealed record Row(string Id, int SortIndex, bool Done);

    private static IEnumerable<Row> Derived(IEnumerable<Row> src) => src.OrderBy(r => r.Id);

    [Fact]
    public void 未拖过时走派生序()
    {
        var rows = new List<Row> { new("c", 0, false), new("a", 0, false), new("b", 0, false) };
        Assert.False(ManualOrder.IsActive(rows, r => r.SortIndex));
        Assert.Equal(new[] { "a", "b", "c" }, ManualOrder.Apply(rows, r => r.SortIndex, unsetGoesFirst: false, Derived).Select(r => r.Id));
    }

    [Fact]
    public void 拖过之后手工序接管()
    {
        var rows = new List<Row> { new("a", 3, false), new("b", 1, false), new("c", 2, false) };
        Assert.True(ManualOrder.IsActive(rows, r => r.SortIndex));
        Assert.Equal(new[] { "b", "c", "a" }, ManualOrder.Apply(rows, r => r.SortIndex, unsetGoesFirst: false, Derived).Select(r => r.Id));
    }

    [Fact]
    public void 未标号项落头_沿用便签新项在最上的口径()
    {
        var rows = new List<Row> { new("a", 1, false), new("new", 0, false), new("b", 2, false) };
        Assert.Equal(new[] { "new", "a", "b" },
            ManualOrder.Apply(rows, r => r.SortIndex, unsetGoesFirst: true, Derived).Select(r => r.Id));
    }

    [Fact]
    public void 未标号项落尾_沿用待办新项在未完成组末尾的口径()
    {
        var rows = new List<Row> { new("a", 1, false), new("new", 0, false), new("b", 2, false) };
        Assert.Equal(new[] { "a", "b", "new" },
            ManualOrder.Apply(rows, r => r.SortIndex, unsetGoesFirst: false, Derived).Select(r => r.Id));
    }

    [Fact]
    public void 主键恒先分组_手工序不跨完成态()
    {
        // 待办：未完成在前是恒定主键，手工序只在组内生效 —— 拖拽不会把已完成项拖进未完成区
        var rows = new List<Row> { new("done1", 1, true), new("todo2", 2, false), new("todo1", 3, false) };
        var ordered = ManualOrder.Apply(rows, r => r.SortIndex, unsetGoesFirst: false, Derived, r => r.Done);
        Assert.Equal(new[] { "todo2", "todo1", "done1" }, ordered.Select(r => r.Id));
    }

    [Fact]
    public void 主键分组下未拖过仍走派生序()
    {
        var rows = new List<Row> { new("b", 0, true), new("a", 0, false) };
        Assert.Equal(new[] { "a", "b" },
            ManualOrder.Apply(rows, r => r.SortIndex, unsetGoesFirst: false, Derived, r => r.Done).Select(r => r.Id));
    }

    [Fact]
    public void 重排写回一到n且不再留未标号()
    {
        var rows = new List<Row> { new("a", 0, false), new("b", 0, false), new("c", 0, false) };
        ManualOrder.Reindex(new[] { rows[2], rows[0], rows[1] }, (r, i) => rows[rows.IndexOf(r)] = r with { SortIndex = i });
        Assert.Equal(new[] { 2, 3, 1 }, rows.Select(r => r.SortIndex));
        Assert.True(ManualOrder.IsActive(rows, r => r.SortIndex));
    }

    [Fact]
    public void 空列表与单项不炸()
    {
        Assert.Empty(ManualOrder.Apply(new List<Row>(), r => r.SortIndex, unsetGoesFirst: true, Derived));
        var one = new List<Row> { new("a", 0, false) };
        Assert.Equal(new[] { "a" }, ManualOrder.Apply(one, r => r.SortIndex, unsetGoesFirst: true, Derived).Select(r => r.Id));
    }
}
