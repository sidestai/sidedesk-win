using System;
using System.Windows;

namespace SideDesk.UI.Yaml;

/// <summary>
/// AGENT 卡宿主节点分派（#877）：单独分片承载，不进冻结名单里的 <c>UiHostNodes.cs</c>
/// （与 <see cref="UiHostNodeRegistry"/> 把分派表搬出巨类同一动机）。
/// </summary>
public static partial class UiRenderer
{
    /// <summary>AGENT 项目列表宿主节点：items 类型直通（项目聚合原对象），行视觉与空态在节点里；
    /// 行点击（打开项目目录）与实时刷新归宿主。</summary>
    private static UIElement RenderAgentBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Services.AgentProject>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到项目列表的路径（数据源未提供或类型不符）");

        return Nodes.AgentBoardNode.Create(items);
    }
}