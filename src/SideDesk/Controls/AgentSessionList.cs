using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services.AgentGateway;

namespace SideDesk.Controls;

/// <summary>
/// 会话列表条（#592）：把宿主侧会话记录渲染成一列可点项，供 Agent 模式恢复历史会话。
/// <para>
/// 独立成类而不是塞进 AIChatDialog：那个类是冻结的巨类（ADR-0011，类聚合只减不增），
/// 新职责进来必须先自立门户；这也让「列表怎么渲染」能脱离对话框单独看。
/// </para>
/// <para>
/// 不可恢复的会话（引擎未声明 resume）**只列为文本、不给按钮**——按 #592 的验收：
/// 不提供「点了没反应」的入口。
/// </para>
/// </summary>
internal static class AgentSessionList
{
    /// <summary>会话列表入口按钮（挂在输入区；文案复用既有键，不新增）。</summary>
    public static Button BuildEntryButton(Action onClick)
    {
        var button = new Button
        {
            Content = Framework.Lang.T("aiChat.agentSessions"),
            MinHeight = 34,
            Margin = new Thickness(0, 0, 5, 0),
        }.Res(FrameworkElement.StyleProperty, "GhostButtonStyle");
        button.Click += (_, _) => onClick();
        DockPanel.SetDock(button, Dock.Left);
        return button;
    }

    /// <summary>渲染列表条；无记录时显示空态文案。</summary>
    public static Border Build(IReadOnlyList<AgentSessionRecord> records, bool resumeSupported,
        Action<AgentSessionRecord> onPick)
    {
        var title = new TextBlock
        {
            Text = Framework.Lang.T("aiChat.agentSessions"),
            Margin = new Thickness(0, 0, 0, 6),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");

        var rows = new StackPanel();
        if (records.Count == 0)
        {
            var empty = new TextBlock { Text = Framework.Lang.T("aiChat.agentNoSessions"), TextWrapping = TextWrapping.Wrap };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
            rows.Children.Add(empty);
        }
        foreach (var record in records)
        {
            var label = $"{record.Title} · {record.Engine} · {FormatTime(record.LastUsedAt)}";
            if (resumeSupported && !string.IsNullOrEmpty(record.EngineSessionId))
            {
                var pick = record;
                var button = new Button { Content = label, MinHeight = 26, Margin = new Thickness(0, 0, 0, 4) }
                    .Res(FrameworkElement.StyleProperty, "StandardButtonStyle");
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Click += (_, _) => onPick(pick);
                rows.Children.Add(button);
            }
            else
            {
                // 不可恢复（或没有锚点）：只展示，不给入口
                var line = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
                line.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
                rows.Children.Add(line);
            }
        }

        var bar = new Border
        {
            CornerRadius = Services.ThemeTokens.Radius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 380,
            Child = rows,
        };
        bar.SetResourceReference(Border.BackgroundProperty, "BrushInputBG");
        return bar;
    }

    /// <summary>列表里的时间：只到分钟（列表是给人扫的，秒级无意义）。</summary>
    private static string FormatTime(long unixMs)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("MM-dd HH:mm");
        }
        catch (ArgumentOutOfRangeException ex)
        {
            // 时间戳越界（记录被手改过）：显示占位，不让列表整体崩；但要留痕，否则损坏无从追查
            Framework.RuntimeLog.Info("[AgentGateway] 会话记录时间戳越界（显示占位）: " + ex.Message);
            return "-";
        }
    }
}
