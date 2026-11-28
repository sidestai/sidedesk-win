using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using SideDesk.Views;

namespace SideDesk.UI;

/// <summary>
/// 「AGENT」卡片的内容构建体（#877）。放在 UI 层而非 <see cref="NativeModePanel"/> 分片：
/// 面板类在巨类冻结名单里（ADR-0011 只减不增），新卡逻辑落这里，面板侧只留一行分派 + 一次包裹
/// （与 <see cref="LiveScreenshotCardBuilder"/> / <see cref="ModuleUiCardBuilder"/> 同款先例）。
/// <para>
/// <b>刷新模型</b>：订阅 <see cref="AgentWatchService.Changed"/>（首个订阅者起轮询、末个退订停轮询），
/// 事件可能在后台线程（轮询定时器），经 <see cref="UiDispatch.Post"/> 切回 UI 线程再动视觉；
/// 项目集合不变时 <see cref="AgentBoardNode.TryUpdate"/> 就地更新徽标/副行，集合变化则重建板面。
/// 内容 <c>Loaded</c> 挂订阅、<c>Unloaded</c> 退订——面板不可见即停，不做无谓扫描。
/// </para>
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：行点击是否响应取决于 <c>ctx.IsEditMode</c>。</para>
/// </summary>
internal static class AgentCardBuilder
{
    /// <summary>构建卡片内容（不含外框；包裹由面板侧 WrapWidget 做）。</summary>
    internal static UIElement Build(PanelItem item, PanelCardContext ctx)
    {
        var service = Composition.AppContainer.Resolve<AgentWatchService>();
        var view = UiCardHost.Build("agent", new AgentSource(service, item.AgentTracked), null, out var reason);
        if (view == null)
            return DeclFailedTip(reason);

        // 稳定容器：板面（集合变化时）整体换子元素，Loaded/Unloaded 挂在容器上不随板面重建丢失
        var root = new StackPanel();
        var board = (FrameworkElement)view.Element;
        root.Children.Add(board);
        var node = (AgentBoardNode)board.Tag;
        WireRowClicks(node, ctx);

        void OnChanged()
        {
            UiDispatch.Post(() =>
            {
                var projects = service.ProjectsForCard(item.AgentTracked);
                if (node.TryUpdate(projects)) return;
                var fresh = AgentBoardNode.Create(projects, item.AgentTracked != null);
                node = (AgentBoardNode)((FrameworkElement)fresh).Tag;
                WireRowClicks(node, ctx);
                root.Children.Clear();
                root.Children.Add(fresh);
            });
        }

        // 先退订再挂保证幂等：Loaded 之前到达的首轮快照不丢，重复 Loaded 也不残留多份订阅
        root.Loaded += (_, _) => { service.Changed -= OnChanged; service.Changed += OnChanged; };
        root.Unloaded += (_, _) => service.Changed -= OnChanged;
        return root;
    }

    /// <summary>卡片自定义菜单：管理任务（勾选跟踪哪些项目）+ 管理 Hook（安装/卸载推送）。</summary>
    internal static ContextMenu BuildCardMenu(PanelItem item, PanelCardContext ctx)
    {
        var menu = new ContextMenu();
        var tasksMi = new MenuItem { Header = Lang.T("nativePanel.manageTasks") };
        tasksMi.Click += (_, _) => AgentTaskManager.Show(item, ctx);
        var hooksMi = new MenuItem { Header = Lang.T("nativePanel.manageHooks") };
        hooksMi.Click += (_, _) => ShowHookManager(ctx);
        menu.Items.Add(tasksMi);
        menu.Items.Add(hooksMi);
        return menu;
    }

    /// <summary>行点击打开项目目录（编辑模式下不响应，与好友占位点击同点）。</summary>
    private static void WireRowClicks(AgentBoardNode node, PanelCardContext ctx)
    {
        foreach (var (row, _, _, _, project) in node.Rows)
        {
            row.MouseLeftButtonUp += (_, _) =>
            {
                if (ctx.IsEditMode) return;
                if (!Directory.Exists(project.ProjectPath)) return;
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{project.ProjectPath}\"") { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    RuntimeLog.Warn("agent.watch", $"打开项目目录失败 {project.ProjectPath}：{ex.Message}");
                }
            };
        }
    }

    /// <summary>声明不可用时的降级内容：把原因写给用户看（ADR-0018 §6，绝不静默消失）。</summary>
    private static UIElement DeclFailedTip(string? reason)
    {
        RuntimeLog.Warn("ui.yaml", $"卡片 agent 降级（声明不可用）：{reason}");
        var tip = new TextBlock
        {
            Text = Lang.TF("nativePanel.cardDeclFailed", "agent"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 6, 2, 6)
        };
        UiTokens.SetBrush(tip, TextBlock.ForegroundProperty, "text.muted");
        tip.FontSize = UiTokens.Font("small");
        return tip;
    }

    /// <summary>
    /// Hook 管理器对话框（#877）：列出检测到的 AI 编程平台，每个已安装产品可一键安装/卸载 Hook。
    /// 安装会合并写入该产品 settings.json 的 hooks 字段（保留其余键并备份），写前弹确认。
    /// </summary>
    internal static void ShowHookManager(PanelCardContext ctx)
    {
        var service = Composition.AppContainer.Resolve<AgentWatchService>();

        var dialog = new ThemedWindow
        {
            Title = Lang.T("nativePanel.manageHooks"),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            CloseOnEscape = true,
            Owner = ctx.MainWindow
        };
        dialog.SetResourceReference(Window.BackgroundProperty, "BrushDialogBG");
        dialog.SetResourceReference(Window.ForegroundProperty, "BrushTextMain");

        var root = new StackPanel { Margin = new Thickness(20) };
        var heading = new TextBlock
        {
            Text = Lang.T("nativePanel.manageHooks"),
            FontWeight = FontWeights.Bold,
            FontSize = UiTokens.Font("bodyPlus"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
        root.Children.Add(heading);

        var intro = new TextBlock
        {
            Text = Lang.T("agentWatch.hookIntro"),
            FontSize = UiTokens.Font("small"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        intro.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
        root.Children.Add(intro);

        var rowsPanel = new StackPanel();
        root.Children.Add(rowsPanel);

        void RenderRows()
        {
            rowsPanel.Children.Clear();
            foreach (var p in service.Platforms)
                rowsPanel.Children.Add(BuildPlatformRow(p, dialog, service, RenderRows));
        }
        RenderRows();

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var redetectBtn = new Button
        {
            Content = Lang.T("agentWatch.redetect"),
            Width = 90,
            Margin = new Thickness(0, 0, 10, 0)
        };
        redetectBtn.SetResourceReference(Button.StyleProperty, "StandardButtonStyle");
        redetectBtn.Click += (_, _) => RenderRows();
        var closeBtn = new Button { Content = Lang.T("common.close"), Width = 70 };
        closeBtn.SetResourceReference(Button.StyleProperty, "PrimaryButtonStyle");
        closeBtn.Click += (_, _) => dialog.Close();
        btnPanel.Children.Add(redetectBtn);
        btnPanel.Children.Add(closeBtn);
        root.Children.Add(btnPanel);

        dialog.Content = root;
        dialog.ShowDialog();
    }

    /// <summary>单个平台行：显示名 + 安装/Hook 状态文案；已安装且支持 Hook 时给安装/卸载按钮。</summary>
    private static UIElement BuildPlatformRow(AgentPlatformInfo p, Window dialog, AgentWatchService service, Action rerender)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };

        string statusText;
        if (!p.IsInstalled) statusText = Lang.T("agentWatch.notInstalled");
        else if (!p.HookSupported) statusText = Lang.T("agentWatch.hookUnsupported");
        else statusText = p.HookInstalled ? Lang.T("agentWatch.hookInstalled") : Lang.T("agentWatch.hookNotInstalled");

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = p.DisplayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = UiTokens.Font("bodyPlus")
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
        info.Children.Add(name);
        var status = new TextBlock
        {
            Text = statusText,
            FontSize = UiTokens.Font("small"),
            Margin = new Thickness(0, 2, 0, 0)
        };
        status.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
        info.Children.Add(status);
        DockPanel.SetDock(info, Dock.Left);
        row.Children.Add(info);

        if (p.IsInstalled && p.HookSupported)
        {
            var btn = new Button
            {
                Content = p.HookInstalled ? Lang.T("agentWatch.uninstallHook") : Lang.T("agentWatch.installHook"),
                Width = 90,
                VerticalAlignment = VerticalAlignment.Center
            };
            btn.SetResourceReference(Button.StyleProperty, p.HookInstalled ? "StandardButtonStyle" : "PrimaryButtonStyle");
            btn.Click += (_, _) =>
            {
                if (p.HookInstalled)
                {
                    if (!ThemedMessageBox.Confirm(dialog, Lang.TF("agentWatch.uninstallConfirm", p.DisplayName), Lang.T("nativePanel.manageHooks")))
                        return;
                    service.UninstallHook(p.Id);
                }
                else
                {
                    if (!ThemedMessageBox.Confirm(dialog, Lang.TF("agentWatch.installConfirm", p.DisplayName), Lang.T("agentWatch.installHook")))
                        return;
                    bool ok = service.InstallHook(p.Id);
                    ThemedMessageBox.Show(dialog, Lang.T(ok ? "agentWatch.installSuccess" : "agentWatch.installFailed"), Lang.T("nativePanel.manageHooks"));
                }
                rerender();
            };
            DockPanel.SetDock(btn, Dock.Right);
            row.Children.Add(btn);
        }

        return row;
    }
}