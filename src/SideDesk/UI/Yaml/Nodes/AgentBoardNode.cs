using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// AGENT 卡的**项目行**宿主自绘节点（#877）：每行 = 运行数徽标（中性底 + 状态色数字）+ 项目名 + 副行
/// （平台 · 会话总数 · 最近活动时间）；无项目时给弱化空态提示。同平台同项目路径的会话聚合成一行。
///
/// <para><b>边界</b>：节点画行与空态；**行点击（打开项目目录）与实时刷新**归宿主 ——
/// 节点把每行的徽标数字与副行经 <see cref="Rows"/> 暴露，宿主订阅 <see cref="AgentWatchService.Changed"/>
/// 后调 <see cref="TryUpdate"/> 就地更新（项目集合不变时），集合变化则重建（与好友卡「就地更新暴露的子元素」同款）。</para>
///
/// <para>颜色与字号全走 token（<c>status.agent*</c> / <c>bg.input</c> / <c>text.main</c> / <c>text.muted</c>、
/// <c>small</c> / <c>tiny</c>）；行用 DockPanel 末子填充，文字按卡片真实宽度省略。</para>
/// </summary>
public sealed class AgentBoardNode
{
    private readonly List<(FrameworkElement Row, TextBlock BadgeText, TextBlock Sub, AgentProject Project)> _rows = new();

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

    /// <summary>行原语（宿主 Wire 用）：Row 挂点击打开项目目录，BadgeText/Sub 供就地刷新。</summary>
    public IReadOnlyList<(FrameworkElement Row, TextBlock BadgeText, TextBlock Sub, AgentProject Project)> Rows => _rows;

    /// <summary>
    /// 就地刷新：项目集合（平台+路径序列）不变时更新徽标数字/颜色/副行并返回 true；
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
            var (row, badgeText, sub, _) = _rows[i];
            badgeText.Text = p.RunningCount.ToString();
            UiTokens.SetBrush(badgeText, TextBlock.ForegroundProperty, StatusSemantic(p.Status));
            sub.Text = FormatSub(p);
            row.ToolTip = p.ProjectPath;
            _rows[i] = (row, badgeText, sub, p);
        }
        return true;
    }

    /// <summary>运行状态 → 语义色（status.agent* 常量组）。</summary>
    public static string StatusSemantic(AgentSessionStatus status) => status switch
    {
        AgentSessionStatus.Running => "status.agentRunning",
        AgentSessionStatus.Idle => "status.agentIdle",
        _ => "status.agentOffline"
    };

    /// <summary>运行状态 → 文案。</summary>
    public static string StatusLabel(AgentSessionStatus status) => status switch
    {
        AgentSessionStatus.Running => Framework.Lang.T("agentWatch.status.running"),
        AgentSessionStatus.Idle => Framework.Lang.T("agentWatch.status.idle"),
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

        // 运行数徽标：中性底（bg.input）保证深浅主题下数字可读，数字本身着状态色（运行中绿/空闲灰/离线琥珀）
        var badge = new Border
        {
            Width = 22,
            Height = 18,
            CornerRadius = ThemeTokens.Radius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = StatusLabel(p.Status)
        };
        UiTokens.SetBrush(badge, Border.BackgroundProperty, "bg.input");
        var badgeText = new TextBlock
        {
            Text = p.RunningCount.ToString(),
            FontSize = UiTokens.Font("tiny"),
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.SetBrush(badgeText, TextBlock.ForegroundProperty, StatusSemantic(p.Status));
        badge.Child = badgeText;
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

        _rows.Add((row, badgeText, sub, p));
        return row;
    }
}