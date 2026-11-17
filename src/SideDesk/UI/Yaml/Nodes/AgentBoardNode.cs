using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// AGENT 卡的**项目行**宿主自绘节点（#877）：每行 = 运行数徽标（状态色底：运行绿/待处理橙/已完成白/停止红
/// + 固定深色数字，数字取 BadgeCount，运行中再叠旋转高光）+ 项目名 + 副行（平台 · 会话总数 · 最近活动时间）；
/// 无项目时给弱化空态提示。同平台同项目路径的会话聚合成一行。
///
/// <para><b>边界</b>：节点画行与空态；**行点击（打开项目目录）与实时刷新**归宿主 ——
/// 节点把每行的徽标与副行经 <see cref="Rows"/> 暴露，宿主订阅 <see cref="AgentWatchService.Changed"/>
/// 后调 <see cref="TryUpdate"/> 就地更新（项目集合不变时），集合变化则重建（与好友卡「就地更新暴露的子元素」同款）。</para>
///
/// <para>颜色与字号全走 token（<c>status.agent*</c> 底 / <c>status.agentBadgeText</c> 数字 /
/// <c>status.agentRunningSheen</c> 旋转高光 / <c>text.main</c> / <c>text.muted</c>、
/// <c>small</c> / <c>tiny</c>）；行用 DockPanel 末子填充，文字按卡片真实宽度省略。</para>
/// </summary>
public sealed class AgentBoardNode
{
    private readonly List<(FrameworkElement Row, Border Badge, TextBlock BadgeText, TextBlock Sub, AgentProject Project)> _rows = new();

    private AgentBoardNode() { }

    /// <summary>工厂：按项目列表建行；空列表给空态提示（已配置跟踪但无勾选/无匹配时换跟踪空态文案）。</summary>
    public static UIElement Create(IReadOnlyList<AgentProject> projects, bool trackedConfigured = false)
    {
        var node = new AgentBoardNode();
        var panel = new StackPanel();
        if (projects.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = Framework.Lang.T(trackedConfigured ? "agentWatch.trackedEmpty" : "agentWatch.empty"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 8)
            };
            UiTokens.SetBrush(empty, TextBlock.ForegroundProperty, "text.muted");
            empty.FontSize = UiTokens.Font("small");
            panel.Children.Add(empty);
        }
        else
        {
            foreach (var p in projects)
                panel.Children.Add(node.BuildRow(p));
        }
        panel.Tag = node;   // 宿主 Wire 阶段取回实例
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Row 挂点击打开项目目录，Badge/BadgeText/Sub 供就地刷新。</summary>
    public IReadOnlyList<(FrameworkElement Row, Border Badge, TextBlock BadgeText, TextBlock Sub, AgentProject Project)> Rows => _rows;

    /// <summary>
    /// 就地刷新：项目集合（平台+路径序列）不变时更新徽标数字/底色/旋转态/副行并返回 true；
    /// 集合有增删或调序时返回 false，由宿主重建列表。
    /// </summary>
    public bool TryUpdate(IReadOnlyList<AgentProject> projects)
    {
        if (projects.Count != _rows.Count) return false;
        for (int i = 0; i < projects.Count; i++)
        {
            if (_rows[i].Project.PlatformId != projects[i].PlatformId
                || _rows[i].Project.ProjectPath != projects[i].ProjectPath)
                return false;
        }
        for (int i = 0; i < projects.Count; i++)
        {
            var p = projects[i];
            var (row, badge, badgeText, sub, _) = _rows[i];
            badgeText.Text = p.BadgeCount.ToString();
            ApplyBadgeStatus(badge, badgeText, p.Status);
            sub.Text = FormatSub(p);
            row.ToolTip = p.ProjectPath;
            _rows[i] = (row, badge, badgeText, sub, p);
        }
        return true;
    }

    /// <summary>
    /// 徽标底色/数字/旋转态随状态切换：运行中=旋转高光绿底，待处理=橙底，已完成=白底（中性弱提示），停止=红底；数字恒为固定深色。
    /// 旋转高光由常量表渐变克隆而来（克隆才有独立 RotateTransform 可供动画），离开运行态即停表并换纯色底。
    /// </summary>
    private static void ApplyBadgeStatus(Border badge, TextBlock text, AgentSessionStatus status)
    {
        UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "status.agentBadgeText");
        if (status == AgentSessionStatus.Running)
        {
            if (badge.Background is LinearGradientBrush) return;   // 已在旋转：保持相位，不重启动画
            UiTokens.SetBrush(badge, Border.BackgroundProperty, "status.agentRunningSheen");
            if (badge.Background is LinearGradientBrush shared)
            {
                var sheen = shared.Clone();
                badge.Background = sheen;
                if (sheen.RelativeTransform is RotateTransform spin)
                    spin.BeginAnimation(RotateTransform.AngleProperty,
                        new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(1.6))) { RepeatBehavior = RepeatBehavior.Forever });
            }
            return;
        }
        if (badge.Background is LinearGradientBrush old && old.RelativeTransform is RotateTransform oldSpin)
            oldSpin.BeginAnimation(RotateTransform.AngleProperty, null);
        UiTokens.SetBrush(badge, Border.BackgroundProperty, StatusSemantic(status));
    }

    /// <summary>运行状态 → 语义色（status.agent* 常量组）。</summary>
    public static string StatusSemantic(AgentSessionStatus status) => status switch
    {
        AgentSessionStatus.Running => "status.agentRunning",
        AgentSessionStatus.Idle => "status.agentIdle",
        AgentSessionStatus.Completed => "status.agentCompleted",
        _ => "status.agentOffline"
    };

    /// <summary>运行状态 → 文案。</summary>
    public static string StatusLabel(AgentSessionStatus status) => status switch
    {
        AgentSessionStatus.Running => Framework.Lang.T("agentWatch.status.running"),
        AgentSessionStatus.Idle => Framework.Lang.T("agentWatch.status.idle"),
        AgentSessionStatus.Completed => Framework.Lang.T("agentWatch.status.completed"),
        _ => Framework.Lang.T("agentWatch.status.offline")
    };

    /// <summary>副行：平台 · 会话总数 · 最近活动（当天只显示时分，跨天补日期）。</summary>
    public static string FormatSub(AgentProject p)
    {
        string time = p.LastActivity.Date == DateTime.Now.Date
            ? p.LastActivity.ToString("HH:mm")
            : p.LastActivity.ToString("MM-dd HH:mm");
        return $"{p.Platform} · {Framework.Lang.TF("agentWatch.sessionCount", p.TotalCount)} · {time}";
    }

    private UIElement BuildRow(AgentProject p)
    {
        // DockPanel 末子填充：文字列拿到卡片真实剩余宽度，省略号随窄栏生效（固定 MaxWidth 会溢出窄卡）
        var row = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(0, 2, 0, 2),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = p.ProjectPath
        };

        // 运行数徽标：状态色为底（运行绿/待处理橙/停止红）+ 固定深色数字保证三色底上均可读；
        // 窄芯片（MinWidth 随位数自适应），运行中叠旋转高光提示活动
        var badge = new Border
        {
            MinWidth = 16,
            Height = 16,
            Padding = new Thickness(2, 0, 2, 0),
            CornerRadius = ThemeTokens.Radius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = StatusLabel(p.Status)
        };
        var badgeText = new TextBlock
        {
            Text = p.BadgeCount.ToString(),
            FontSize = UiTokens.Font("tiny"),
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        badge.Child = badgeText;
        ApplyBadgeStatus(badge, badgeText, p.Status);
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = p.ProjectName.Length > 0 ? p.ProjectName : p.ProjectPath,
            FontSize = UiTokens.Font("small"),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UiTokens.SetBrush(title, TextBlock.ForegroundProperty, "text.main");
        col.Children.Add(title);

        var sub = new TextBlock
        {
            Text = FormatSub(p),
            FontSize = UiTokens.Font("tiny"),
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UiTokens.SetBrush(sub, TextBlock.ForegroundProperty, "text.muted");
        col.Children.Add(sub);
        row.Children.Add(col);

        _rows.Add((row, badge, badgeText, sub, p));
        return row;
    }
}