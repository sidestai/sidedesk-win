using System;
using System.Collections.Generic;
using System.Windows;

namespace SideDesk.UI.Yaml;

/// <summary>
/// 宿主自绘节点的**分派表**（ADR-0017 §5 的开放点）。
///
/// <para><b>为什么单独一张表</b>：分派原先写在 <c>UiHostNodes.cs</c> 的一个 <c>switch</c> 里，
/// 而那个文件在 <c>check-ui-decoupling</c> 的文件行数冻结名单里（只减不增）——
/// 于是"加一个节点"这件事被冻结卡住。搬到这里后：分派处**只查表**，
/// 新节点在这张表里加一行即可，<c>UiHostNodes.cs</c> 反而净变短。</para>
///
/// <para><b>新增节点仍需两处同名登记</b>（缺一即被门禁拦）：本表 + <see cref="UiRenderer.RenderableTypes"/>
/// + <c>resources/ui/nodes.v1.json</c> 的白名单。三者不一致时权威道（check-ui-yaml）与渲染期都会报错。</para>
/// </summary>
public static partial class UiRenderer
{
    /// <summary>节点构建器：<c>(node, ctx, source, path, here)</c> → 元素（null = 本节点不渲染）。</summary>
    private delegate UIElement? HostNodeBuilder(UiNode node, Ctx ctx, string source, string path, string here);

    private static readonly Dictionary<string, HostNodeBuilder> HostNodeBuilders = new(StringComparer.Ordinal)
    {
        ["Preset"] = (n, c, s, p, _) => RenderPreset(n, c, s, p),
        ["SignalLightBoard"] = (n, c, _, _, h) => RenderSignalLightBoard(n, c, h),
        ["Carousel"] = (n, c, _, _, h) => RenderCarousel(n, c, h),
        ["RatioBar"] = (n, c, _, _, h) => RenderRatioBar(n, c, h),
        ["PieChart"] = (n, c, _, _, h) => RenderPieChart(n, c, h),
        ["PomodoroTimer"] = (n, c, _, _, h) => RenderPomodoroTimer(n, c, h),
        ["StickyBoard"] = (n, c, _, _, h) => RenderStickyBoard(n, c, h),
        ["DeskNoteBoard"] = (n, c, _, _, h) => RenderDeskNoteBoard(n, c, h),
        ["TodoBoard"] = (n, c, _, _, h) => RenderTodoBoard(n, c, h),
        ["WebView"] = (n, c, _, _, h) => RenderWebView(n, c, h),
        ["ClipboardBoard"] = (n, c, _, _, h) => RenderClipboardBoard(n, c, h),
        ["ClipboardHistoryBoard"] = (n, c, _, _, h) => RenderClipboardHistoryBoard(n, c, h),
        ["CheckInBoard"] = (n, c, _, _, h) => RenderCheckInBoard(n, c, h),
        ["EmployeeBoard"] = (n, c, _, _, h) => RenderEmployeeBoard(n, c, h),
        ["PluginHost"] = (n, c, _, _, h) => RenderPluginHost(n, c, h),
        ["FriendBoard"] = (n, c, _, _, h) => RenderFriendBoard(n, c, h),
        ["AgentBoard"] = (n, c, _, _, h) => RenderAgentBoard(n, c, h),
        ["TimerBoard"] = (n, c, _, _, h) => RenderTimerBoard(n, c, h),
        ["CountdownBoard"] = (n, c, _, _, h) => RenderCountdownBoard(n, c, h),
        ["FileAreaBoard"] = (n, c, _, _, h) => RenderFileAreaBoard(n, c, h),
        ["List"] = (n, c, s, _, h) => RenderList(n, c, s, h),
        ["Badge"] = (n, c, _, _, h) => RenderBadge(n, c, h),
        ["CalendarGrid"] = (n, c, _, _, h) => RenderCalendarGrid(n, c, h),
        ["FileDrop"] = (n, c, _, _, h) => RenderFileDrop(n, c, h),
        // 批 1（#657）：富文本与折叠——DSH 那类 agent 界面的最小缺口
        ["Markdown"] = (n, c, _, _, h) => RenderMarkdown(n, c, h),
        ["Collapsible"] = (n, c, s, _, h) => RenderCollapsible(n, c, s, h),
        ["TextBox"] = (n, c, s, _, h) => RenderTextBox(n, c, s, h),
        ["CodeBlock"] = (n, c, s, _, h) => RenderCodeBlock(n, c, s, h),
        ["AnsiText"] = (n, c, s, _, h) => RenderAnsiText(n, c, s, h),
        ["Diff"] = (n, c, s, _, h) => RenderDiff(n, c, s, h),
        ["ConfirmBar"] = (n, c, s, _, h) => RenderConfirmBar(n, c, s, h),
        ["Image"] = (n, c, s, _, h) => RenderImage(n, c, s, h),
        ["Tree"] = (n, c, s, _, h) => RenderTree(n, c, s, h),
        ["Select"] = (n, c, s, _, h) => RenderSelect(n, c, s, h),
    };
}
