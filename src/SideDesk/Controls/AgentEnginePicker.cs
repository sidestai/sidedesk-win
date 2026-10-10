using System;
using System.Collections.Generic;
using System.Windows.Controls;
using SideDesk.Services;
using SideDesk.Services.AgentGateway;

namespace SideDesk.Controls;

/// <summary>
/// Agent 引擎下拉的装配与「上次选择」记忆（#592 拆分，逻辑原在 AIChatDialog 里）。
/// <para>
/// 独立成类的原因与 <see cref="AgentSessionList"/> 同：AIChatDialog 是冻结的巨类（ADR-0011，
/// 类聚合只减不增），新职责必须先自立门户。这段逻辑天然与对话框其余部分无关——
/// 它只碰下拉控件与设置接缝。
/// </para>
/// </summary>
internal static class AgentEnginePicker
{
    /// <summary>引擎项 Tag 前缀（与 WebModeTag 同风格的多路复用标记）。</summary>
    public const string TagPrefix = "__agent__:";

    /// <summary>把引擎项挂进下拉（幂等：同 Tag 不重复挂）。agent 项恒在 web 项之后。</summary>
    public static void AppendItems(ComboBox combo, IReadOnlyList<AgentGatewayClient.SessionEngineInfo>? engines)
    {
        if (engines == null) return;
        foreach (var engine in engines)
        {
            var tag = TagPrefix + engine.Id;
            var exists = false;
            foreach (ComboBoxItem item in combo.Items)
            {
                if (Equals(item.Tag, tag)) { exists = true; break; }
            }
            if (exists) continue;
            combo.Items.Add(new ComboBoxItem
            {
                Content = engine.DisplayName + Framework.Lang.T("aiChat.agentSuffix"),
                Tag = tag,
            });
        }
    }

    /// <summary>回选用户上次显式选择的引擎（选中即触发 SelectionChanged → 切模式）。</summary>
    public static void RestoreSelection(ComboBox combo, string savedEngine)
    {
        if (savedEngine.Length == 0) return;
        var tag = TagPrefix + savedEngine;
        foreach (ComboBoxItem item in combo.Items)
        {
            if (Equals(item.Tag, tag)) { combo.SelectedItem = item; return; }
        }
    }

    /// <summary>清除引擎记忆（回选语义只认最后一次显式选择；程序性切换不调这里）。</summary>
    public static void ClearMemory(IGeneralSeam seam)
    {
        if (seam.AgentEngine.Length == 0) return;
        seam.AgentEngine = "";
        seam.Save();
    }

    /// <summary>某个引擎是否声明了恢复能力（会话列表是否给恢复入口的判据，见 #592）。</summary>
    public static bool SupportsResume(IReadOnlyList<AgentGatewayClient.SessionEngineInfo>? engines, string? engine) =>
        engines != null && engine != null && Find(engines, engine)?.Resume == true;

    private static AgentGatewayClient.SessionEngineInfo? Find(IReadOnlyList<AgentGatewayClient.SessionEngineInfo> engines, string engine)
    {
        foreach (var e in engines)
        {
            if (e.Id == engine) return e;
        }
        return null;
    }
}
