using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services.AgentGateway;

namespace SideDesk.Controls;

/// <summary>
/// 权限确认条（#575）：把边车上抛的 <c>permission_request</c> 渲染成一排可点选项 + 一条拒绝，
/// 并管住这条 UI 的挂/撤生命周期。
/// <para>
/// 独立成类而不是塞进 AIChatDialog：那个类是冻结的巨类（ADR-0011，类聚合只减不增），
/// 新职责进来必须先自立门户（与 <see cref="AgentSessionList"/> 同款处置）。
/// </para>
/// <para>
/// 边车已按 #361 批 3 的约定把 ACP 的 <c>session/request_permission</c> 改成上抛（不再自动应答）：
/// 宿主不接这一路的结果是引擎一直等应答、回合永不结束，而界面上没有任何提示。选项清单与
/// requestId 都随事件到达，本类只负责把用户的选择转达给宿主。
/// </para>
/// </summary>
internal sealed class AgentPermissionBar
{
    private readonly Border _bar;

    private AgentPermissionBar(Border bar, string title) { _bar = bar; Title = title; }

    /// <summary>条上标题（宿主写进状态栏用，避免再取一次词）。</summary>
    public string Title { get; }

    /// <summary>条根控件（E2E 观察面：宿主从中递归找按钮做真实点击，见 AIChatDialog 的观测面小节）。</summary>
    internal Border RootForTest => _bar;

    /// <summary>渲染确认条；<paramref name="onAnswer"/> 收 null = 拒绝。</summary>
    public static AgentPermissionBar Build(
        IReadOnlyList<AgentGatewayClient.PermissionOptionInfo>? options,
        string toolName,
        Action<string?> onAnswer)
    {
        var title = new TextBlock
        {
            Text = Framework.Lang.TF("aiChat.agentPermissionTitle", toolName),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");

        var choiceRow = new WrapPanel();
        foreach (var opt in options ?? Array.Empty<AgentGatewayClient.PermissionOptionInfo>())
        {
            if (string.IsNullOrEmpty(opt.OptionId)) continue;
            var optionId = opt.OptionId!;
            var choose = new Button
            {
                Content = string.IsNullOrEmpty(opt.Name) ? optionId : opt.Name,
                MinHeight = 28,
                MinWidth = 72,
                Margin = new Thickness(0, 0, 6, 0),
            }.Res(FrameworkElement.StyleProperty, "StandardButtonStyle");
            choose.Click += (_, _) => onAnswer(optionId);
            choiceRow.Children.Add(choose);
        }

        var reject = new Button
        {
            Content = Framework.Lang.T("aiChat.agentPermissionReject"),
            MinHeight = 28,
            MinWidth = 72,
        }.Res(FrameworkElement.StyleProperty, "GhostButtonStyle");
        reject.Click += (_, _) => onAnswer(null);
        choiceRow.Children.Add(reject);

        var bar = new Border
        {
            CornerRadius = Services.ThemeTokens.Radius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 380,
            Child = new StackPanel { Children = { title, choiceRow } },
        };
        bar.SetResourceReference(Border.BackgroundProperty, "BrushInputBG");
        return new AgentPermissionBar(bar, title.Text);
    }

    /// <summary>挂到聊天栈尾。</summary>
    public void AttachTo(Panel host) => host.Children.Add(_bar);

    /// <summary>从聊天栈撤下——避免留下按不动的悬挂 UI。</summary>
    public void DetachFrom(Panel host) => host.Children.Remove(_bar);
}
