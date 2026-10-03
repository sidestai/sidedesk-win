using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「待办」卡片的宿主侧（[UI-2] #72 Stage 4e 批次）：构建声明式卡片
/// （<c>resources/ui/cards/todo.yaml</c>）+ 宿主自绘节点 <see cref="TodoBoardNode"/>。
///
/// <para><b>混合形态</b>（同 signal-light / image-carousel / sticky-notes）：行视觉与行内状态在节点里；
/// 勾选落库、点击详情、右键菜单需要对话框与配置保存，全在宿主 —— 按位置
/// <c>Rows[i] ↔ 排序后第 i 条待办</c> 接线（节点与宿主同走 <see cref="TodoSource.Ordered"/>，排序口径只有一份）。</para>
///
/// <para><b>为什么样式在这里补</b>：复选框样式的键在主文件（那里本就是它的取用点，删掉旧的行构建器后
/// 主文件的耦合计数净额不增）；新分片的主题耦合额度为 0，故节点只建裸勾选框，宿主 Wire 时套样式。</para>
///
/// <para><b>留在主文件的</b>：<c>ShowTodoDetail</c>（详情窗口，十余处主题键取用 —— 搬进新文件会把新文件的
/// 耦合额度顶爆，属 Views 层的后续批次）与 <c>TodoReminderTick</c>（跨卡片扫描所有面板的提醒，非单卡职责）。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>（<c>CardCtx</c>）：本分片不出现宿主的私有状态名
/// （check-ui-decoupling 规则 [5] 已把本文件登记进受检名单）。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildTodoCard(PanelItem item)
    {
        item.TodoItems ??= new List<TodoItem>();

        var source = new TodoSource(item);
        var view = UiCardHost.Build("todo", source, null, out var reason);

        UIElement content;
        if (view == null)
        {
            content = DeclFailedTip("todo", reason);
        }
        else
        {
            var board = (TodoBoardNode)((FrameworkElement)view.Element).Tag;
            var ordered = TodoSource.Ordered(item);

            // 宿主 Wire：位置对应是节点契约（Rows[i] ↔ ordered[i]）
            for (var i = 0; i < board.Rows.Count && i < ordered.Count; i++)
                WireTodoRow(item, ordered[i], board.Rows[i].Row, board.Rows[i].Check, board.Rows[i].TextHost);

            content = view.Element;

            // 空列表提示：点击直接弹出添加待办对话框
            if (ordered.Count == 0)
            {
                var stack = new StackPanel();
                stack.Children.Add(content);
                stack.Children.Add(BuildEmptyAddTip(
                    Framework.Lang.T("nativePanel.noTodosClickTo"), () => ShowTodoDialog(item)));
                content = stack;
            }
        }

        if (item.SkipWrapper)
            return content;

        // 标题栏「+」弹出添加待办对话框
        return WrapWidget(Framework.Lang.T("common.todayTodos"), content, item, () => ShowTodoDialog(item));
    }

    /// <summary>一行待办的宿主行为：勾选落库与重绘、点击开详情、右键菜单（删除 / 隐藏外框）</summary>
    private void WireTodoRow(PanelItem item, TodoItem todo, FrameworkElement row, CheckBox check, FrameworkElement textHost)
    {
        check.Style = GetTodoCheckBoxStyle();   // 样式键留在主文件（新文件主题耦合额度为 0）
        check.Checked += (_, _) => SetTodoDone(item, todo, done: true);
        check.Unchecked += (_, _) => SetTodoDone(item, todo, done: false);

        textHost.MouseLeftButtonUp += (_, _) => ShowTodoDetail(todo, item);

        var menu = new ContextMenu();
        var del = new MenuItem { Header = Framework.Lang.T("common.delete") };
        del.Click += (_, _) =>
        {
            item.TodoItems?.Remove(todo);
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        menu.Items.Add(del);

        var hideMi = new MenuItem
        {
            Header = Framework.Lang.T("common.hideModuleFrame"),
            IsCheckable = true,
            IsChecked = item.HideFrame
        };
        hideMi.Click += (_, _) =>
        {
            item.HideFrame = hideMi.IsChecked;
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        menu.Items.Add(hideMi);
        row.ContextMenu = menu;
    }

    private void SetTodoDone(PanelItem item, TodoItem todo, bool done)
    {
        todo.IsDone = done;
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }

    /// <summary>弹出对话框添加新待办（自主文件迁来，状态改走 CardCtx）</summary>
    private void ShowTodoDialog(PanelItem panelItem)
    {
        panelItem.TodoItems ??= new List<TodoItem>();
        var dialog = new TodoDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            panelItem.TodoItems.Add(dialog.Result);
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        }
    }

    /// <summary>弹出对话框编辑已有待办（自主文件迁来，状态改走 CardCtx）</summary>
    private void EditTodo(TodoItem todo, PanelItem panelItem)
    {
        var dialog = new TodoDialog(todo) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        }
    }
}
