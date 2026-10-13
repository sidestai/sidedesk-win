using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **可折叠容器节点**（#657）：标题常显、内容默认收起，点标题展开。
///
/// <para>用途正是 agent 界面里最常见的那类区块：工具调用的过程、长列表的分组——
/// "先给结论，详情按需展开"。此前声明式只能平铺（<c>Section</c> 是静态小标题，
/// <c>List</c> 没有折叠），长会话因此没法收敛成可读的样子。</para>
///
/// <para>用 WPF 原生 <see cref="Expander"/>：外观随宿主主题（不写视觉字面量），
/// <c>open</c> 给初值——注意它是**构建时**求值（与 <c>if</c> 同口径），展开/收起之后归控件自己管。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderCollapsible(UiNode node, Ctx ctx, string source, string here)
    {
        var expander = new Expander { IsExpanded = Prop(node, "open") == "true" };
        ApplyValueSlot(node, "label", ctx, here, v => expander.Header = v);

        var kids = RenderChildren(node, ctx, source, here);
        var body = new StackPanel();
        foreach (var kid in kids) body.Children.Add(kid);
        expander.Content = kids.Count == 1 ? kids[0] : body;

        ApplyCommon(expander, node, ctx, here);
        return expander;
    }
}
