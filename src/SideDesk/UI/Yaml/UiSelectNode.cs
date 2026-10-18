using System;
using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **下拉选择节点**（#657 批 2）：模型选择、预设切换这类"从一组里挑一个"的动作。
///
/// <para><b>选项来源与 <c>Repeat</c> 同款</b>：<c>repeat: {source, as}</c> 给出集合，
/// 每项按**约定字段** <c>label</c>（显示）与 <c>value</c>（取值）来——不解成模板子树，
/// 因为下拉项的形态是固定的，让声明去写模板只是把简单的事复杂化。</para>
///
/// <para><b>选中值怎么出去</b>：<c>change</c> 事件带值派发（复用 <c>TextBox</c> 那条带值通道）——
/// 宿主不用去猜"用户选了哪一项"。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderSelect(UiNode node, Ctx ctx, string source, string here)
    {
        var combo = new ComboBox { MinWidth = 96 };
        ApplyFontSize(node, "size", ctx, combo, Control.FontSizeProperty);

        var asName = node.RepeatAs ?? "";
        var srcPath = node.RepeatSource ?? "";
        if (asName.Length == 0 || srcPath.Length == 0 || ctx.Data == null
            || !ctx.Data.TryGetItems(srcPath, out var items))
        {
            Log($"{here} 的 select 缺 source/as 或取不到集合");
            ApplyCommon(combo, node, ctx, here);
            return combo;
        }

        var action = node.Events.TryGetValue("change", out var act) ? act : null;
        var selectedPath = Prop(node, "selected");        // 可选：{path} 指向当前值
        var current = ctx.Resolve(Strip(selectedPath), out var cv) ? cv?.ToString() ?? "" : "";

        var prefix = asName + ".";                       // 作用域路径要带前缀（Ctx.Resolve 按 'as.' 找作用域）
        foreach (var item in items)
        {
            var itemCtx = ctx.WithScope(asName, item);
            var label = itemCtx.Resolve(prefix + "label", out var lv) ? lv?.ToString() ?? "" : "";
            var value = itemCtx.Resolve(prefix + "value", out var vv) ? vv?.ToString() ?? "" : label;
            var entry = new ComboBoxItem { Content = label, Tag = value };
            if (value == current) entry.IsSelected = true;
            combo.Items.Add(entry);
        }

        if (action != null)
        {
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem { Tag: string chosen }) DispatchValue(ctx, combo, action, chosen, here);
            };
        }

        ApplyCommon(combo, node, ctx, here);
        return combo;
    }

    /// <summary>把 <c>{path}</c> 的壳去掉；空串原样返回。</summary>
    private static string Strip(string slot) =>
        slot.Length >= 2 && slot[0] == '{' && slot[^1] == '}' ? slot[1..^1] : slot;
}
