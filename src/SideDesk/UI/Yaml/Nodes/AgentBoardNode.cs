using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// AGENT 卡的**会话行**宿主自绘节点（#877）：每行 = 状态圆点 + 会话标题 + 副行
/// （状态文字 · 项目名 · 最近活动时间）；无会话时给弱化空态提示。
///
/// <para><b>边界</b>：节点画行与空态；**行点击（打开项目目录）与实时刷新**归宿主 ——
/// 节点把每行的圆点与副行经 <see cref="Rows"/> 暴露，宿主订阅 <see cref="AgentWatchService.Changed"/>
/// 后调 <see cref="TryUpdate"/> 就地更新（会话集合不变时），集合变化则重建（与好友卡「就地更新暴露的子元素」同款）。</para>
///
/// <para>颜色与字号全走 token（<c>status.agent*</c> / <c>text.main</c> / <c>text.muted</c>、
/// <c>small</c> / <c>tiny</c>）；行用 DockPanel 末子填充，文字按卡片真实宽度省略。</para>
/// </summary>
public sealed class AgentBoardNode
{
    private const double DotSize = 8;

    private readonly List<(FrameworkElement Row, Border Dot, TextBlock Sub, AgentSession Session)> _rows = new();

    private AgentBoardNode() { }

    /// <summary>工厂：按会话列表建行；空列表给空态提示（已配置跟踪但无勾选/无匹配时换跟踪空态文案）。</summary>
    public static UIElement Create(IReadOnlyList<AgentSession> sessions, bool trackedConfigured = false)
    {
        var node = new AgentBoardNode();
        var panel = new StackPanel();
        if (sessions.Count == 0)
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
            foreach (var s in sessions)
                panel.Children.Add(node.BuildRow(s));
        }
        panel.Tag = node;   // 宿主 Wire 阶段取回实例
        return panel;
    }

    /// <summary>行原语（宿主 Wire 用）：Row 挂点击打开项目目录，Dot/Sub 供就地刷新。</summary>
    public IReadOnlyList<(FrameworkElement Row, Border Dot, TextBlock Sub, AgentSession Session)> Rows => _rows;

    /// <summary>
    /// 就地刷新：会话集合（平台+id 序列）不变时更新状态点/副行/提示并返回 true；
    /// 集合有增删或调序时返回 false，由宿主重建列表。
    /// </summary>
    public bool TryUpdate(IReadOnlyList<AgentSession> sessions)
    {
        if (sessions.Count != _rows.Count) return false;
        for (int i = 0; i < sessions.Count; i++)
        {
            if (_rows[i].Session.Platform != sessions[i].Platform
                || _rows[i].Session.SessionId != sessions[i].SessionId)
                return false;
        }
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            var (row, dot, sub, _) = _rows[i];
            UiTokens.SetBrush(dot, Border.BackgroundProperty, StatusSemantic(s.Status));
            dot.ToolTip = StatusLabel(s.Status);
            sub.Text = FormatSub(s);
            row.ToolTip = s.ProjectPath;
            _rows[i] = (row, dot, sub, s);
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

    /// <summary>副行：状态 · 项目名 · 最近活动（当天只显示时分，跨天补日期）。</summary>
    public static string FormatSub(AgentSession s)
    {
        string time = s.LastActivity.Date == DateTime.Now.Date
            ? s.LastActivity.ToString("HH:mm")
            : s.LastActivity.ToString("MM-dd HH:mm");
        return $"{StatusLabel(s.Status)} · {s.ProjectName} · {time}";
    }

    private UIElement BuildRow(AgentSession s)
    {
        // DockPanel 末子填充：文字列拿到卡片真实剩余宽度，省略号随窄栏生效（固定 MaxWidth 会溢出窄卡）
        var row = new DockPanel
        {
            LastChildFill = true,
            Margin = new Thickness(0, 2, 0, 2),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = s.ProjectPath
        };

        var dot = new Border
        {
            Width = DotSize,
            Height = DotSize,
            CornerRadius = new CornerRadius(DotSize / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = StatusLabel(s.Status)
        };
        UiTokens.SetBrush(dot, Border.BackgroundProperty, StatusSemantic(s.Status));
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = s.Title.Length > 0 ? s.Title : s.SessionId,
            FontSize = UiTokens.Font("small"),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UiTokens.SetBrush(title, TextBlock.ForegroundProperty, "text.main");
        col.Children.Add(title);

        var sub = new TextBlock
        {
            Text = FormatSub(s),
            FontSize = UiTokens.Font("tiny"),
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UiTokens.SetBrush(sub, TextBlock.ForegroundProperty, "text.muted");
        col.Children.Add(sub);
        row.Children.Add(col);

        _rows.Add((row, dot, sub, s));
        return row;
    }
}