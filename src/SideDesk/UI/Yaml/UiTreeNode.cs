using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **树节点**（#657 批 2）：把「带层级的平铺列表」渲染成缩进行，点一行派一个动作。
///
/// <para><b>数据形态是平铺的</b>：集合里每一项自带 <c>depth</c>（0 = 根）与 <c>label</c>，
/// 渲染器按 depth 给左缩进。为什么不做成"项里嵌子集合"的递归形态：数据源协议
/// （<see cref="IUiDataSource.TryGetItems"/>）只有一层，递归要新开一条嵌套协议；
/// 平铺 + depth 用现有协议就能表达同一棵树，且更抗深层数据。</para>
///
/// <para><b>v1 不做折叠</b>：展开/收起要么靠递归协议，要么在数据源侧把子树展开成平铺
/// （后者现在就能做——模板里用 <c>Collapsible</c> 包一个 <c>Repeat</c> 也表达得了）。
/// 这一枚补的是"层级看得见 + 行可点"，不是完整的树控件。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderTree(UiNode node, Ctx ctx, string source, string here)
    {
        var panel = new StackPanel();
        var asName = node.RepeatAs ?? "";
        var srcPath = node.RepeatSource ?? "";
        if (asName.Length == 0 || srcPath.Length == 0 || ctx.Data == null
            || !ctx.Data.TryGetItems(srcPath, out var items))
        {
            Log($"{here} 的树缺 source/as 或取不到集合");
            return panel;
        }

        var action = node.Events.TryGetValue("select", out var act) ? act : null;
        var prefix = asName + ".";                       // 作用域路径要带前缀（Ctx.Resolve 按 'as.' 找作用域）
        foreach (var item in items)
        {
            var rowCtx = ctx.WithScope(asName, item);
            var label = rowCtx.Resolve(prefix + "label", out var lv) ? lv?.ToString() ?? "" : "";
            var depth = rowCtx.Resolve(prefix + "depth", out var dv) && double.TryParse(dv?.ToString(), out var d) ? (int)d : 0;

            var row = new TextBlock
            {
                Text = label,
                Margin = new Thickness(depth * 14, 2, 0, 2),   // 缩进 = 层级 × 14
                Cursor = action != null ? System.Windows.Input.Cursors.Hand : null,
            };
            UiTokens.SetBrush(row, TextBlock.ForegroundProperty, depth == 0 ? "text.main" : "text.secondary");
            if (action != null)
            {
                var value = label;
                row.MouseLeftButtonUp += (_, _) => DispatchValue(ctx, row, action, value, here);
            }
            panel.Children.Add(row);
        }

        ApplyCommon(panel, node, ctx, here);
        return panel;
    }
}
