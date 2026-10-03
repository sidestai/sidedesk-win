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
/// 「倒计时」卡片的宿主侧（[UI-2] #72 Stage 4e 第十四批）：构建声明式卡片
/// （<c>resources/ui/cards/countdown.yaml</c>）+ 宿主自绘节点 <see cref="CountdownBoardNode"/>。
///
/// <para><b>混合形态</b>：卡片视觉与三态外观在节点里（经 <c>MarkRunning</c> / <c>MarkPaused</c> /
/// <c>MarkFinished</c> 三个语义方法更新）；**每秒 tick、到期判定与提醒（闪烁 / 弹窗 / 休眠 / 关机）、
/// 启动与暂停的结算落库、行右键菜单（编辑 / 重置 / 删除 / 设置 / 隐藏外框 / 置顶 / 删除模块）
/// 与编辑对话框**都在宿主 —— 按位置 <c>Rows[i]</c> 接线。</para>
///
/// <para><b>本批顺带收尾</b>：主文件里的 <c>BuildPlayIcon</c> 与 <c>BuildCircleButtonTemplate</c>
/// 的最后一个调用点就在本卡（它们与计时器卡共享，故上一批保留未删）—— 卡片迁移完成后两枚 helper
/// 在主文件里失去全部调用点，同批删除。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片不引用宿主的私有状态名，已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildCountdownCard(PanelItem item)
    {
        item.CountdownItems ??= new List<CountdownItem>();

        var source = new CountdownSource(item, CardCtx.IsEditMode);
        var view = UiCardHost.Build("countdown", source, null, out var reason);

        UIElement content;
        if (view == null)
        {
            content = DeclFailedTip("countdown", reason);
        }
        else
        {
            var board = (CountdownBoardNode)((FrameworkElement)view.Element).Tag;
            var items = item.CountdownItems;

            // 宿主 Wire：位置对应是节点契约（Rows[i] ↔ items[i]）
            for (var i = 0; i < board.Rows.Count && i < items.Count; i++)
                WireCountdownCard(item, board.Rows[i]);

            content = view.Element;

            // 空列表提示：点击直接弹出添加倒计时对话框（与旧实现同点：加在卡片所在的那个容器里）
            if (items.Count == 0 && view.Element is Panel root)
                root.Children.Add(BuildEmptyAddTip(
                    Framework.Lang.T("nativePanel.noCountdownsClickTo"), () => ShowAddCountdownDialog(item)));
        }

        // 基于 ModuleControl 基础组件包装
        var module = CreateModuleControl(Framework.Lang.T("nativePanel.countdown"), item);
        var addMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addCountdown") };
        addMi.Click += (_, _) => ShowAddCountdownDialog(item);
        module.AddCustomMenuItem(addMi);
        module.SetContent(content);
        return module;
    }

    /// <summary>一张倒计时卡的宿主行为：右键菜单八项、启动/暂停点击（结算落库 + 每秒 tick）、编辑字形点击</summary>
    private void WireCountdownCard(PanelItem item,
        (FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, CountdownItem Countdown) row)
    {
        var cd = row.Countdown;

        // 右键菜单：倒计时级 + 卡片级操作
        var cardMenu = new ContextMenu();
        var editMi = new MenuItem { Header = Framework.Lang.T("nativePanel.editCountdown") };
        editMi.Click += (_, _) => ShowCountdownEditDialog(cd, item);
        cardMenu.Items.Add(editMi);
        var resetMi = new MenuItem { Header = Framework.Lang.T("common.reset") };
        resetMi.Click += (_, _) =>
        {
            cd.IsRunning = false;
            cd.StartTime = null;
            cd.RemainingSeconds = cd.TotalSeconds;
            cd.IsFinished = false;
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        cardMenu.Items.Add(resetMi);
        var deleteMi = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteCountdown") };
        deleteMi.Click += (_, _) => DeleteCountdown(cd, item);
        cardMenu.Items.Add(deleteMi);
        cardMenu.Items.Add(new Separator());
        cardMenu.Items.Add(BuildSettingsMenuItem(item, Framework.Lang.T("nativePanel.countdown")));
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

        // 运行中：启动每秒刷新（控件卸载时自动停）
        if (cd.IsRunning && !cd.IsFinished)
            StartCountdownTick(cd, row.TimeDisplay, item, row.Toggle, row.Card);

        row.Toggle.Click += (_, _) =>
        {
            if (cd.IsFinished)
            {
                // 已到期：点击重新开始（重置后启动）
                cd.RemainingSeconds = cd.TotalSeconds;
                cd.IsFinished = false;
            }

            if (!cd.IsRunning)
            {
                // 启动 / 继续
                if (cd.RemainingSeconds <= 0) cd.RemainingSeconds = cd.TotalSeconds;
                cd.IsRunning = true;
                cd.StartTime = DateTime.Now;
                CardCtx.ConfigManager?.Save();
                StartCountdownTick(cd, row.TimeDisplay, item, row.Toggle, row.Card);
                CountdownBoardNode.MarkRunning(row.Toggle, row.TimeDisplay);
            }
            else
            {
                // 暂停：结算剩余
                if (cd.StartTime.HasValue)
                    cd.RemainingSeconds = Math.Max(0, cd.RemainingSeconds - (DateTime.Now - cd.StartTime.Value).TotalSeconds);
                cd.IsRunning = false;
                cd.StartTime = null;
                CardCtx.ConfigManager?.Save();
                CountdownBoardNode.MarkPaused(row.Toggle, row.TimeDisplay, cd);
            }
        };

        row.Edit.Click += (_, _) => ShowCountdownEditDialog(cd, item);
    }
}
