using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 便签卡的自绘节点与数据源（[UI-2] #72 Stage 4e 批次）。钉住四件事：
/// ① 行视觉逐项对齐旧实现（行高 22 / 18×18 透明 ✕ / 末端省略号 / tooltip 200 字截断）；
/// ② 位置契约 <c>Rows[i] ↔ 第 i 条便签</c>；③ 编辑模式下的 hover 显隐（绑定模式下 ✕ 从不出现）；
/// ④ 真卡片声明端到端渲染。断言前先让元素成形（Measure/Arrange）。
/// </summary>
public class StickyBoardTests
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

    private static PanelItem ItemWith(params StickyNote[] notes)
        => new() { StickyNotes = notes.ToList() };

    private static StickyNote Note(string content, int minutesAgo)
        => new() { Content = content, UpdatedAt = DateTime.Now.AddMinutes(-minutesAgo) };

    /// <summary>手动 raise 鼠标进出事件（悬停行为在无窗口的测试里只能这样验）</summary>
    private static void Raise(UIElement target, RoutedEvent evt)
        => target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = evt });

    [Fact]
    public void 行数等于便签数_且位置契约成立()
    {
        Sta(() =>
        {
            var notes = new List<StickyNote> { Note("A", 1), Note("B", 2) };
            var el = StickyBoardNode.Create(notes, editMode: false);

            var panel = Assert.IsType<StackPanel>(el);
            var board = Assert.IsType<StickyBoardNode>(panel.Tag);
            Assert.Equal(2, panel.Children.Count);
            Assert.Equal(2, board.Rows.Count);
            Assert.Same(panel.Children[0], board.Rows[0].Row);   // 宿主 Wire 全靠这条位置对应
            Assert.Same(panel.Children[1], board.Rows[1].Row);
        });
    }

    [Fact]
    public void 行的视觉与旧实现一致_行高与按钮与tooltip截断()
    {
        Sta(() =>
        {
            var longContent = new string('字', 250);
            var el = StickyBoardNode.Create(new List<StickyNote> { Note(longContent, 1) }, editMode: false);
            var board = (StickyBoardNode)((StackPanel)el).Tag;
            var (row, del, pin) = board.Rows[0];

            Assert.Equal(22d, row.Height);
            Assert.Equal(new Thickness(2, 1, 2, 1), row.Margin);

            // 删除按钮：18×18 / 透明底 / 无边框 / 默认折叠（hover 才显形）
            Assert.Equal(18d, del.Width);
            Assert.Equal(18d, del.Height);
            Assert.Same(System.Windows.Media.Brushes.Transparent, del.Background);
            Assert.Equal(new Thickness(0), del.BorderThickness);
            Assert.Equal(Visibility.Collapsed, del.Visibility);
            Assert.Equal(Lang.T("common.delete"), del.ToolTip);

            // 钉选切换按钮（issue #300）：13×13 checkbox 观感小方块，默认未钉选 → tooltip 为「钉选到桌面」
            Assert.Equal(13d, pin.Width);
            Assert.Equal(13d, pin.Height);
            Assert.Equal(new Thickness(1), pin.BorderThickness);
            Assert.Equal(Lang.T("sticky.pinToDesktop"), pin.ToolTip);

            // 预览文本：可渲染彩色 emoji 的控件（便签内容可含 emoji）、末端省略号、tooltip 截断 200 字 + ...
            // 行内子元素顺序（DockPanel.Children）：[0]=✕删除(Dock.Right) [1]=钉选(Dock.Left) [2]=预览文本
            var text = Assert.IsType<Emoji.Wpf.TextBlock>(Assert.IsType<DockPanel>(row).Children[2]);
            Assert.Equal(new string('字', 30) + "…", text.Text);   // 模型 Preview：首行 30 字 + 省略号
            Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
            Assert.Equal(new string('字', 200) + "...", Assert.IsType<string>(text.ToolTip));
        });
    }

    [Fact]
    public void 编辑模式_hover才显示删除按钮_绑定模式恒折叠()
    {
        Sta(() =>
        {
            var el = StickyBoardNode.Create(new List<StickyNote> { Note("A", 1) }, editMode: true);
            var board = (StickyBoardNode)((StackPanel)el).Tag;
            var (row, del, _) = board.Rows[0];

            Assert.Equal(Visibility.Collapsed, del.Visibility);
            Raise(row, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Visible, del.Visibility);
            Raise(row, UIElement.MouseLeaveEvent);
            Assert.Equal(Visibility.Collapsed, del.Visibility);

            var el2 = StickyBoardNode.Create(new List<StickyNote> { Note("A", 1) }, editMode: false);
            var board2 = (StickyBoardNode)((StackPanel)el2).Tag;
            var (row2, del2, _) = board2.Rows[0];
            Raise(row2, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Collapsed, del2.Visibility);   // 绑定模式下 ✕ 从不出现
        });
    }

    [Fact]
    public void 数据源_倒序与编辑模式字符串()
    {
        var item = ItemWith(Note("旧", 10), Note("新", 1));
        var src = new StickyNoteSource(item, editMode: true);

        Assert.True(src.TryGet("sn.notes", out var v));
        var ordered = Assert.IsAssignableFrom<IReadOnlyList<StickyNote>>(v);
        Assert.Equal("新", ordered[0].Content);   // 更新时间倒序（与旧实现的 OrderByDescending 同）
        Assert.Equal("旧", ordered[1].Content);

        Assert.True(src.TryGet("sn.editMode", out var on));
        Assert.Equal("true", on);
        Assert.True(new StickyNoteSource(item, false).TryGet("sn.editMode", out var off));
        Assert.Equal("false", off);
        Assert.False(src.TryGet("sn.nope", out _));

        // 排序口径只有一份：静态方法与实例取值必须同序
        Assert.Equal(StickyNoteSource.Ordered(item).Select(n => n.Id),
                     ordered.Select(n => n.Id));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var item = ItemWith(Note("一条便签", 1));
            var src = new StickyNoteSource(item, editMode: true);
            var view = UiCardHost.Build("sticky-notes", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var panel = Assert.IsType<StackPanel>(view!.Element);
            var board = Assert.IsType<StickyBoardNode>(panel.Tag);
            Assert.Single(board.Rows);
            Assert.Equal(Lang.T("nativePanel.stickyNotes"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
