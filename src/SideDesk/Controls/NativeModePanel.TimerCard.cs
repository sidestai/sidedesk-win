using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「计时器」卡片的宿主侧（[UI-2] #72 Stage 4e 第十三批，**主面板路径**）：构建声明式卡片
/// （<c>resources/ui/cards/timer.yaml</c>）+ 宿主自绘节点 <see cref="TimerBoardNode"/>。
///
/// <para><b>混合形态</b>：卡片视觉与两态圆钮外观在节点里；**每秒刷新定时器**、开关计时的落库与
/// 每日活跃回写、行右键菜单（编辑 / 删除 / 设置 / 置顶 / 删除模块）与编辑对话框都在宿主 ——
/// 按位置 <c>Rows[i]</c> 接线。</para>
///
/// <para><b>刻意不做的事</b>：旧实现只在**构建时**按运行态决定时间显示的颜色，点击开始后不立即变色 ——
/// 本批沿用该行为（点击时只换圆钮外观），否则就是一次外观变化。</para>
///
/// <para><b>快捷分组的复制版不在本批</b>：<c>QuickGroupUIService.WidgetBuilding.cs</c> 里另有一份
/// 视觉已漂移的计时器卡实现，统一它是一次有意的、可见的改动，应单独成批。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片不引用宿主的私有状态名，已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildTimerCard(PanelItem item)
    {
        item.TimerItems ??= new List<TimerItem>();

        var source = new TimerSource(item, CardCtx.IsEditMode);
        var view = UiCardHost.Build("timer", source, null, out var reason);

        UIElement content;
        if (view == null)
        {
            content = DeclFailedTip("timer", reason);
        }
        else
        {
            var board = (TimerBoardNode)((FrameworkElement)view.Element).Tag;
            var items = item.TimerItems;

            // 宿主 Wire：位置对应是节点契约（Rows[i] ↔ items[i]）
            for (var i = 0; i < board.Rows.Count && i < items.Count; i++)
                WireTimerCard(item, board.Rows[i]);

            content = view.Element;

            // 空列表提示：点击直接添加计时器（与旧实现同点：加在卡片所在的那个容器里，不多包一层）
            if (items.Count == 0 && view.Element is Panel root)
                root.Children.Add(BuildEmptyAddTip(
                    Framework.Lang.T("nativePanel.noTimersClickTo"), () => AddTimer(item)));
        }

        // 基于 ModuleControl 基础组件包装
        var module = CreateModuleControl(Framework.Lang.T("nativePanel.timer"), item);
        var addTimerMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addTimer") };
        addTimerMi.Click += (_, _) => AddTimer(item);
        module.AddCustomMenuItem(addTimerMi);
        module.SetContent(content);
        return module;
    }

    private void AddTimer(PanelItem item)
    {
        item.TimerItems ??= new List<TimerItem>();
        item.TimerItems.Add(new TimerItem());
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }

    /// <summary>一张计时器卡的宿主行为：右键菜单六项、开关点击（落库 + 每日活跃回写 + 启动每秒刷新）、编辑字形点击</summary>
    private void WireTimerCard(PanelItem item,
        (FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, TimerItem Timer) row)
    {
        var timer = row.Timer;

        // 右键菜单：计时器级 + 卡片级操作
        var cardMenu = new ContextMenu();
        var editMenuItem = new MenuItem { Header = Framework.Lang.T("common.edit") };
        editMenuItem.Click += (_, _) => ShowTimerEditDialog(timer, item);
        cardMenu.Items.Add(editMenuItem);
        var deleteMenuItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteTimer") };
        deleteMenuItem.Click += (_, _) => DeleteTimer(timer, item);
        cardMenu.Items.Add(deleteMenuItem);
        cardMenu.Items.Add(new Separator());
        cardMenu.Items.Add(BuildSettingsMenuItem(item, Framework.Lang.T("nativePanel.timer")));
        var cardHideMi = new MenuItem
        {
            Header = Framework.Lang.T("common.hideModuleFrame"),
            IsCheckable = true,
            IsChecked = item.HideFrame
        };
        cardHideMi.Click += (_, _) =>
        {
            item.HideFrame = cardHideMi.IsChecked;
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        cardMenu.Items.Add(cardHideMi);
        cardMenu.Items.Add(BuildPinMenuItem(item));
        var cardDelModuleMi = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteModule") };
        cardDelModuleMi.Click += (_, _) => RemovePanel(item);
        cardMenu.Items.Add(cardDelModuleMi);
        row.Card.ContextMenu = cardMenu;

        // 已在运行：启动每秒刷新（控件卸载时自动停）
        if (timer.IsRunning)
            StartTimerUpdate(timer, row.TimeDisplay, item, row.Toggle, row.Card);

        row.Toggle.Click += (_, _) =>
        {
            if (!timer.IsRunning)
            {
                timer.IsRunning = true;
                timer.StartTime = DateTime.Now;
                CardCtx.ConfigManager?.Save();
                StartTimerUpdate(timer, row.TimeDisplay, item, row.Toggle, row.Card);
                TimerBoardNode.ApplyToggleState(row.Toggle, running: true);
            }
            else
            {
                TimeSpan segment = TimeSpan.Zero;
                if (timer.StartTime.HasValue)
                {
                    segment = DateTime.Now - timer.StartTime.Value;
                    timer.ElapsedTime += segment;
                }
                timer.IsRunning = false;
                timer.StartTime = null;
                AccumulateToDailyRecord(timer);
                // 勾选「记录到每日活跃」时：把本次时段时长（分钟）按计时器名称写入每日活跃数据
                if (timer.StoreToDailyActivity && segment.TotalSeconds > 0)
                    WriteTimerToDailyActivity(timer, segment);
                CardCtx.ConfigManager?.Save();
                RenderPanels();
            }
        };

        row.Edit.Click += (_, _) => ShowTimerEditDialog(timer, item);
    }
}
