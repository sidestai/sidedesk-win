using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 待办列表的**行视觉**宿主节点（[UI-2] #72 Stage 4e 批次，与 <see cref="StickyBoardNode"/> 同形）。
///
/// <para><b>边界</b>：行的视觉与行内状态呈现（勾选态、完成后的删除线 + 弱化文字色、任务时间的闹钟图标
/// 与悬停提示、末端省略号、整行悬停提示）自包含；勾选落库与整卡重绘、点击打开详情、右键菜单
/// （删除 / 隐藏外框）归宿主 —— 按 <see cref="Rows"/> 的位置契约接线
/// （第 i 行 ↔ 传给 <see cref="Create"/> 的第 i 条待办）。</para>
///
/// <para><b>勾选框的样式由宿主补</b>：复选框样式的键在 <c>NativeModePanel</c>（那里本就是它的取用点，
/// 删掉旧的行构建器后净额不增）；新文件的主题耦合额度为 0，故节点只建裸 <see cref="CheckBox"/>，
/// 宿主在 Wire 阶段套样式。这是有意的分工，不是遗漏。</para>
///
/// <para><b>视觉逐项搬自旧实现</b>（<c>NativeModePanel.CreateTodoRow</c>）：行外边距 0,0,0,4 /
/// 勾选框居中、右边距 4 / 闹钟图标 body 字号、宽 18、手型光标、悬停显示任务时间与提醒设置 /
/// 文本不换行且末端省略号、完成态删除线 + 弱化色（旧实现按状态二选一取画刷；这里同样按状态选语义名）/
/// 悬停提示「点击查看详情」。文本**不设字号**（旧实现也如此）—— 它继承卡片的字号设置。</para>
/// </summary>
public sealed class TodoBoardNode
{
    private readonly List<(FrameworkElement Row, CheckBox Check, FrameworkElement TextHost)> _rows = new();

    private TodoBoardNode() { }

    /// <summary>工厂：按待办列表建行（顺序由数据源定：未完成在前）。</summary>
    public static UIElement Create(IReadOnlyList<TodoItem> todos)
    {
        var node = new TodoBoardNode();
        var panel = new StackPanel();
        foreach (var todo in todos)
            panel.Children.Add(node.BuildRow(todo));
        panel.Tag = node;   // 宿主 Wire 阶段取回实例（Rows 的位置对应）
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Row 挂右键菜单，Check 挂勾选与样式，TextHost 挂点击详情。</summary>
    public IReadOnlyList<(FrameworkElement Row, CheckBox Check, FrameworkElement TextHost)> Rows => _rows;

    private UIElement BuildRow(TodoItem todo)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

        // 勾选框（左侧）：样式由宿主补（见类注释）
        var check = new CheckBox
        {
            IsChecked = todo.IsDone,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        };
        DockPanel.SetDock(check, Dock.Left);
        row.Children.Add(check);

        // 闹钟图标（紧贴文字左侧；有任务时间时显示，悬停显示具体日期与提醒设置）
        if (todo.DueTime != null)
        {
            var remindText = todo.RemindBeforeMinutes < 0
                ? ""
                : (todo.RemindBeforeMinutes == 0
                    ? Framework.Lang.T("nativePanel.remindOnTime")
                    : Framework.Lang.TF("nativePanel.minutesEarly", todo.RemindBeforeMinutes));
            var clock = new Emoji.Wpf.TextBlock
            {
                Text = "⏰",
                FontSize = TokenFont("body"),
                Width = 18,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 4, 0),
                Cursor = Cursors.Hand,
                ToolTip = $"{todo.DueTime.Value:yyyy-MM-dd HH:mm}{remindText}"
            };
            DockPanel.SetDock(clock, Dock.Left);
            row.Children.Add(clock);
        }

        // 文本（填充剩余空间；完成后加删除线并变灰）
        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        var textBlock = new Emoji.Wpf.TextBlock
        {
            Text = todo.Text,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = todo.IsDone ? TextDecorations.Strikethrough : null
        };
        SetBrush(textBlock, TextBlock.ForegroundProperty, todo.IsDone ? "text.muted" : "text.main");
        textStack.Children.Add(textBlock);
        textStack.ToolTip = Framework.Lang.TF("nativePanel.clickForDetails", todo.Text);
        row.Children.Add(textStack);

        _rows.Add((row, check, textStack));
        return row;
    }

    /// <summary>语义色 → 资源引用（节点自绘无法走 <c>ApplyBrush</c>；键经 token 表取，不出现键字面量）</summary>
    private static void SetBrush(FrameworkElement el, DependencyProperty prop, string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", semantic);
        if (key != null) el.SetResourceReference(prop, key);
    }

    /// <summary>字号语义名 → 缩放后的实际值（与 <see cref="CarouselNode"/> 的同名私有实现同款）</summary>
    private static double TokenFont(string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("font", semantic);
        var v = key == null ? null : System.Windows.Application.Current?.TryFindResource(key);
        return v is double d ? d : 13;
    }
}
