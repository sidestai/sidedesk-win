using SideDesk.Framework;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「数字员工」卡片的宿主侧（[UI-2] #72 Stage 4e 第九批）：构建声明式卡片
/// （<c>resources/ui/cards/employees.yaml</c>）+ 宿主自绘节点 <see cref="EmployeeBoardNode"/>。
///
/// <para><b>混合形态</b>：卡片视觉与状态提示在节点里；**悬停拉后端最新状态**（网络调用）、
/// **点击打开员工网页**、管理 / 选择 / 列数三个菜单与空态提示都在宿主 —— 按位置
/// <c>Rows[i] ↔ 展示列表第 i 个人</c> 接线（展示列表的解析也归宿主：取决于面板记录的 Id 顺序
/// 与员工管理器，见主文件的 <c>ResolveShownEmployees</c>）。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片不引用宿主的私有状态名，已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。头像图片的读取与占位文字复用节点的公开静态
/// <see cref="EmployeeBoardNode.FallbackText"/>（主文件的员工信息对话框同样用它）。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildEmployeeCard(PanelItem item)
    {
        item.DigitalEmployeeIds ??= new List<string>();
        var shown = ResolveShownEmployees(item);
        var columns = Math.Clamp(item.DigitalEmployeeColumns <= 0 ? 3 : item.DigitalEmployeeColumns, 1, 5);

        var source = new EmployeeSource(item, shown);
        var view = UiCardHost.Build("employees", source, null, out var reason);

        UIElement content;
        if (view == null)
        {
            content = DeclFailedTip("employees", reason);
        }
        else
        {
            var board = (EmployeeBoardNode)((FrameworkElement)view.Element).Tag;

            // 宿主 Wire：位置对应是节点契约（Rows[i] ↔ shown[i]）
            for (var i = 0; i < board.Rows.Count && i < shown.Count; i++)
                WireEmployeeCard(board.Rows[i]);

            content = view.Element;

            // 未选择员工 → 提示去菜单里选（旧实现是静态提示，入口在菜单）
            if (shown.Count == 0)
            {
                var stack = new StackPanel();
                stack.Children.Add(content);
                var tip = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noEmployeeSelectedClick"),
                    FontSize = UiTokens.Font("smallPlus"),
                    Opacity = 0.7,
                    Margin = new Thickness(2, 2, 0, 2)
                };
                UiTokens.SetBrush(tip, TextBlock.ForegroundProperty, "text.muted");
                stack.Children.Add(tip);
                content = stack;
            }
        }

        // 基于 ModuleControl 基础组件包装
        var module = CreateModuleControl(Framework.Lang.T("nativePanel.digitalEmployees"), item);

        // 管理数字员工
        var manageMi = new MenuItem { Header = Framework.Lang.T("nativePanel.manageDigitalEmployees") };
        manageMi.Click += (_, _) => OpenDigitalEmployeeManager();
        module.AddCustomMenuItem(manageMi);

        // 选择展示员工（子菜单勾选）
        var selectMi = new MenuItem { Header = Framework.Lang.T("nativePanel.selectEmployeeToDisplay") };
        selectMi.SubmenuOpened += (_, _) => PopulateEmployeeSelectMenu(selectMi, item);
        PopulateEmployeeSelectMenu(selectMi, item);
        module.AddCustomMenuItem(selectMi);

        // 每排列数
        var columnsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.itemsPerRow") };
        for (int c = 1; c <= 5; c++)
        {
            int cc = c;
            var cmi = new MenuItem { Header = cc.ToString(), IsCheckable = true, IsChecked = columns == cc };
            cmi.Click += (_, _) =>
            {
                item.DigitalEmployeeColumns = cc;
                CardCtx.ConfigManager?.Save();
                RenderPanels();
            };
            columnsMi.Items.Add(cmi);
        }
        module.AddCustomMenuItem(columnsMi);

        module.SetContent(content);
        return module;
    }

    /// <summary>一张员工卡的宿主行为：悬停时从后端拉最新状态并就地更新状态点/状态文字；点击打开员工网页</summary>
    private void WireEmployeeCard(
        (FrameworkElement Card, System.Windows.Shapes.Ellipse StatusDot, TextBlock StatusText, DigitalEmployee Employee) row)
    {
        var emp = row.Employee;

        row.Card.MouseEnter += async (_, _) =>
        {
            // 悬停时从后端获取最新状态（我的员工列表）
            var remote = await Composition.AppContainer.Resolve<DigitalEmployeeApiService>().GetMyListAsync();
            if (remote == null) return;
            var match = remote.FirstOrDefault(r => r.Name == emp.Name);
            if (match == null) return;
            await UiDispatch.RunAsync(() =>
            {
                var color = EmployeeBoardNode.StatusColor(match.Status);
                row.StatusDot.Fill = new SolidColorBrush(color);
                row.StatusText.Text = match.StatusText;
                row.StatusText.Foreground = new SolidColorBrush(color);
            });
        };

        row.Card.MouseLeftButtonUp += (_, _) => OpenDigitalEmployeeWebPage(emp);
    }
}
