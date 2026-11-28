using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 剪贴板收藏卡的自绘节点与数据源（[UI-2] #72 Stage 4e 批次）。钉住：① 位置契约
/// <c>Rows[i] ↔ 第 i 条</c>；② 预览文本的三路截断（首行 / 40 字 / 原样）；③ 悬停提示 200 字截断；
/// ④ 编辑模式两路的按钮显隐（删除钮仅编辑模式）；⑤ 数据源收藏时间倒序；⑥ 真卡片端到端渲染。
/// </summary>
public class ClipboardBoardTests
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

    private static PanelItem ItemWith(params ClipboardSavedItem[] clips)
        => new() { ClipboardItems = clips.ToList() };

    private static ClipboardSavedItem Clip(string content, int minutesAgo, string type = "Text")
        => new() { Content = content, ContentType = type, SavedAt = DateTime.Now.AddMinutes(-minutesAgo) };

    private static void Raise(UIElement target, RoutedEvent evt)
        => target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = evt });

    private static DockPanel RowPanel(ClipboardBoardNode board, int i) => (DockPanel)board.Rows[i].Row;

    private static Emoji.Wpf.TextBlock PreviewOf(ClipboardBoardNode board, int i)
        => (Emoji.Wpf.TextBlock)RowPanel(board, i).Children[2];   // [删除钮, 复制钮, 预览]

    [Fact]
    public void 行数等于收藏数_且位置契约成立()
    {
        Sta(() =>
        {
            var clips = new List<ClipboardSavedItem> { Clip("A", 1), Clip("B", 2), Clip("C", 3) };
            var el = ClipboardBoardNode.Create(clips, editMode: false);

            var panel = Assert.IsType<StackPanel>(el);
            var board = Assert.IsType<ClipboardBoardNode>(panel.Tag);
            Assert.Equal(3, panel.Children.Count);
            Assert.Equal(3, board.Rows.Count);
            for (var i = 0; i < 3; i++) Assert.Same(panel.Children[i], board.Rows[i].Row);
        });
    }

    [Fact]
    public void 预览文本_首行与40字两路截断_短文本原样()
    {
        Assert.Equal("原样", ClipboardBoardNode.DisplayText("原样"));
        Assert.Equal("第一行…", ClipboardBoardNode.DisplayText("第一行\n第二行"));
        Assert.Equal("第一行…", ClipboardBoardNode.DisplayText("第一行\r\n第二行"));

        var long40 = new string('字', 40);
        var long41 = new string('字', 41);
        Assert.Equal(long40, ClipboardBoardNode.DisplayText(long40));         // 恰好 40：不截
        Assert.Equal(long40 + "…", ClipboardBoardNode.DisplayText(long41));   // 41：截到 40 加省略号
        Assert.Equal("", ClipboardBoardNode.DisplayText(""));
    }

    [Fact]
    public void 行的视觉与旧实现一致_行高按钮与悬停提示()
    {
        Sta(() =>
        {
            var longContent = new string('字', 250);
            var el = ClipboardBoardNode.Create(new List<ClipboardSavedItem> { Clip(longContent, 1) }, editMode: false);
            var board = (ClipboardBoardNode)((StackPanel)el).Tag;
            var (row, copy, del) = board.Rows[0];

            Assert.Equal(24d, row.Height);
            Assert.Equal(new Thickness(0, 2, 0, 2), row.Margin);
            Assert.Same(Brushes.Transparent, ((DockPanel)row).Background);   // 整行可命中

            Assert.Equal(20d, del.Width);
            Assert.Equal(20d, del.Height);
            Assert.Equal("✕", del.Content);
            Assert.Equal(Lang.T("common.delete"), del.ToolTip);
            Assert.Equal(20d, copy.Width);
            Assert.Equal("⎘", copy.Content);
            Assert.Equal(Lang.T("common.copyToClipboard"), copy.ToolTip);

            var preview = PreviewOf(board, 0);
            Assert.Equal(new string('字', 40) + "…", preview.Text);            // 无换行 → 40 字截断
            Assert.Equal(TextTrimming.CharacterEllipsis, preview.TextTrimming);
            Assert.Equal(new string('字', 200) + "...", Assert.IsType<string>(preview.ToolTip));
        });
    }

    [Fact]
    public void 悬停_编辑模式两钮可见_非编辑模式仅复制钮()
    {
        Sta(() =>
        {
            var el = ClipboardBoardNode.Create(new List<ClipboardSavedItem> { Clip("A", 1) }, editMode: true);
            var board = (ClipboardBoardNode)((StackPanel)el).Tag;
            var (row, copy, del) = board.Rows[0];

            Assert.Equal(Visibility.Collapsed, del.Visibility);
            Assert.Equal(Visibility.Collapsed, copy.Visibility);
            Raise(row, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Visible, del.Visibility);
            Assert.Equal(Visibility.Visible, copy.Visibility);
            Raise(row, UIElement.MouseLeaveEvent);
            Assert.Equal(Visibility.Collapsed, del.Visibility);
            Assert.Equal(Visibility.Collapsed, copy.Visibility);

            var el2 = ClipboardBoardNode.Create(new List<ClipboardSavedItem> { Clip("A", 1) }, editMode: false);
            var board2 = (ClipboardBoardNode)((StackPanel)el2).Tag;
            var (row2, copy2, del2) = board2.Rows[0];
            Raise(row2, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Collapsed, del2.Visibility);   // 绑定模式：删除钮从不出现
            Assert.Equal(Visibility.Visible, copy2.Visibility);    // 复制钮两种模式都可用
        });
    }

    [Fact]
    public void 数据源_收藏时间倒序与编辑模式字符串()
    {
        var item = ItemWith(Clip("旧", 10), Clip("新", 1), Clip("中", 5));
        var src = new ClipboardSource(item, editMode: true);

        Assert.True(src.TryGet("cb.items", out var v));
        var ordered = Assert.IsAssignableFrom<IReadOnlyList<ClipboardSavedItem>>(v);
        Assert.Equal(new[] { "新", "中", "旧" }, ordered.Select(c => c.Content).ToArray());

        Assert.True(src.TryGet("cb.editMode", out var em));
        Assert.Equal("true", em);
        Assert.True(new ClipboardSource(item, false).TryGet("cb.editMode", out var em2));
        Assert.Equal("false", em2);
        Assert.False(src.TryGet("cb.nope", out _));

        // 排序口径只有一份：静态方法与实例取值必须同序
        Assert.Equal(ClipboardSource.Ordered(item).Select(c => c.Id), ordered.Select(c => c.Id));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var item = ItemWith(Clip("一条收藏", 1));
            var src = new ClipboardSource(item, editMode: true);
            var view = UiCardHost.Build("clipboard", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var panel = Assert.IsType<StackPanel>(view!.Element);
            var board = Assert.IsType<ClipboardBoardNode>(panel.Tag);
            Assert.Single(board.Rows);
            Assert.Equal(Lang.T("nativePanel.clipboardFavorites"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
