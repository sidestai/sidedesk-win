using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 剪贴板历史卡的自绘节点与数据源（[UI-2] #72 Stage 4e 第七批）。钉住：① 原地重建的语义
/// （<c>Rebuild</c> 换行、空列表给空态提示）；② 位置契约 <c>Rows[i] ↔ 第 i 条</c>；
/// ③ 预览按内容类型截断（文本类型先取首行再截 30 字；其它类型只截 30 字）；
/// ④ 行视觉（22px / 类型图标与时间提示 / 悬停显形的复制钮）；⑤ 真卡片端到端渲染。
///
/// <para><b>刻意不测</b>：全局历史的内容 —— <c>ClipboardService</c> 是单例且依赖真实剪贴板事件，
/// 测试只验"取得到快照"这一契约，不假设历史里有什么。</para>
/// </summary>
public class ClipboardHistoryNodeTests
{
    private static void Sta(Action body)
    {
        // 取数/渲染路径经组合根取 ClipboardService（ADR-0025，#270 第 6 批）；测试宿主没有 App.OnStartup 的装配
        SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.ClipboardService());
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

    private static ClipboardEntry Entry(string text, ClipboardContentType type = ClipboardContentType.Text,
        List<string>? files = null)
        => new() { Text = text, ContentType = type, FilePaths = files, Time = new DateTime(2026, 10, 3, 9, 30, 0) };

    private static ClipboardHistoryNode BoardOf(UIElement el) => (ClipboardHistoryNode)((FrameworkElement)el).Tag;

    private static void Raise(UIElement target, RoutedEvent evt)
        => target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = evt });

    [Fact]
    public void 原地重建_换行与空态提示()
    {
        Sta(() =>
        {
            var el = ClipboardHistoryNode.Create();
            var board = BoardOf(el);
            var panel = Assert.IsType<StackPanel>(el);

            // 工厂初始即空态：一条提示、零行
            Assert.Empty(board.Rows);
            Assert.Single(panel.Children);
            Assert.IsType<Emoji.Wpf.TextBlock>(panel.Children[0]);

            board.Rebuild(new List<ClipboardEntry> { Entry("A"), Entry("B") });
            Assert.Equal(2, board.Rows.Count);
            Assert.Equal(2, panel.Children.Count);
            for (var i = 0; i < 2; i++) Assert.Same(panel.Children[i], board.Rows[i].Row);

            // 再重建回空：行清空、空态提示回来（宿主在服务事件里反复调它）
            board.Rebuild(Array.Empty<ClipboardEntry>());
            Assert.Empty(board.Rows);
            Assert.Single(panel.Children);
        });
    }

    [Fact]
    public void 位置契约_行的第三条携带数据对象()
    {
        Sta(() =>
        {
            var entries = new List<ClipboardEntry> { Entry("第一条"), Entry("第二条") };
            var el = ClipboardHistoryNode.Create();
            var board = BoardOf(el);
            board.Rebuild(entries);

            Assert.Same(entries[0], board.Rows[0].Entry);
            Assert.Same(entries[1], board.Rows[1].Entry);
        });
    }

    [Fact]
    public void 预览文本_文本类型先取首行_其它类型只截30字()
    {
        // 文本类型：先取首行（补省略号），再截 30 字
        Assert.Equal("第一行…", ClipboardHistoryNode.DisplayText(Entry("第一行\n第二行")));
        var long40 = new string('字', 40);
        Assert.Equal(new string('字', 30) + "…", ClipboardHistoryNode.DisplayText(Entry(long40)));
        Assert.Equal("短", ClipboardHistoryNode.DisplayText(Entry("短")));

        // 文件类型：不做首行截断（路径里可能有换行分隔），只截 30 字
        var filePath = @"C:\a\b\c\" + new string('x', 40);
        var shown = ClipboardHistoryNode.DisplayText(Entry(filePath, ClipboardContentType.File));
        Assert.Equal(filePath.Substring(0, 30) + "…", shown);
    }

    [Fact]
    public void 行视觉_行高类型图标时间提示与悬停显形的复制钮()
    {
        Sta(() =>
        {
            var el = ClipboardHistoryNode.Create();
            var board = BoardOf(el);
            board.Rebuild(new List<ClipboardEntry> { Entry("内容") });
            var (row, copy, entry) = board.Rows[0];
            var panel = (DockPanel)row;

            Assert.Equal(22d, row.Height);
            Assert.Equal(new Thickness(3, 1, 3, 1), row.Margin);

            // 左：内容类型图标（字形与颜色都来自服务），提示是记录时间
            var icon = Assert.IsType<Emoji.Wpf.TextBlock>(panel.Children[0]);
            Assert.False(string.IsNullOrEmpty(icon.Text));
            Assert.Equal("09:30:00", Assert.IsType<string>(icon.ToolTip));
            Assert.NotNull(icon.Foreground);   // 颜色由服务给（非 token，也不是未设）

            // 右：复制钮，悬停才显形
            Assert.Equal("⎘", copy.Content);
            Assert.Equal(20d, copy.Width);
            Assert.Equal(Lang.T("common.copyToClipboard"), copy.ToolTip);
            Assert.Equal(Visibility.Collapsed, copy.Visibility);
            Raise(row, UIElement.MouseEnterEvent);
            Assert.Equal(Visibility.Visible, copy.Visibility);
            Raise(row, UIElement.MouseLeaveEvent);
            Assert.Equal(Visibility.Collapsed, copy.Visibility);
        });
    }

    [Fact]
    public void 数据源_取得到全局历史快照_未知路径为假()
    {
        var src = new ClipboardHistorySource();

        Assert.True(src.TryGet("ch.items", out var v));
        Assert.NotNull(v);
        Assert.IsAssignableFrom<IReadOnlyList<ClipboardEntry>>(v);
        Assert.False(src.TryGet("ch.nope", out _));
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var src = new ClipboardHistorySource();
            var view = UiCardHost.Build("clipboard-history", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var panel = Assert.IsType<StackPanel>(view!.Element);
            var board = Assert.IsType<ClipboardHistoryNode>(panel.Tag);

            // 行数 == 渲染时快照的条数（夹具给的是空列表 → 空态）
            Assert.Empty(board.Rows);
            Assert.Equal(Lang.T("nativePanel.clipboardHistory"), UiCardHost.ResolveTitle(view.Document, src));
        });
    }
}
