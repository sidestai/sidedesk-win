using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// <see cref="UiRenderer"/> 的 Repeat（集合展开）分片。
///
/// <para>为什么单独成文件：ADR-0011 巨类只减不增 —— Repeat 是卡片渲染里唯一
/// "随数据整段重建"的节点（容器可能换形、子树重求值动作要清账），逻辑自成一体，
/// 拆出来既给主文件减负，也让"绑定列数"这类 Repeat 专属规则有明确的家。</para>
/// </summary>
public static partial class UiRenderer
{
    /// <summary>
    /// 集合展开：<c>repeat.source</c> 取集合、<c>repeat.as</c> 给子作用域命名，
    /// 子节点**每项渲染一次**，在 <c>{as.field}</c> 里按字段名向该项取值。
    ///
    /// <para><b>三项设计取舍</b>：</para>
    /// <list type="number">
    /// <item><b>子项的字段由数据源给，不由 YAML 算</b>（ADR-0017 §1：计算归后端）。
    /// 所以每日活跃的"活跃度色块该用哪个语义名"是数据源算好返回的，YAML 只写
    /// <c>color: "{day.level}"</c>。</item>
    /// <item><b>它渲染成一个容器</b>（<c>StackPanel</c>）而不是把子项直接塞进父容器 ——
    /// 后者要把 <c>RenderNode</c> 的返回类型从"一个元素"改成"一串元素"，改动面大。
    /// 代价是 <c>Repeat</c> 放进 <c>Grid</c> 时只占一格；等真有卡片这么用再泛化。</item>
    /// <item><b>集合变化要重建整段子树</b>（不是重求值）：项数可能变。重建时**先清掉自己那段的
    /// 旧重求值动作**，否则每变一次就多积一批指向已丢弃元素的闭包。</item>
    /// </list>
    /// </summary>
    private static UIElement RenderRepeat(UiNode node, Ctx ctx, string source, string here)
    {
        // columns 给了就按 N 列铺开（月度热力图、星期表头）；否则线性排列。
        // **为什么不"让 Repeat 的多个子元素直接进父容器"**：那要把 RenderNode 的返回类型
        // 从"一个元素"改成"一串元素"，并让父容器配合重建 —— 改动面大得多。
        // 这一条是计划允许的"组件能力"（新增的是 Repeat 的排布方式，不是 YAML 的语言特性）。
        // columns 可以是**绑定**（数据看板的列数是用户设置 1-4，宿主经数据源给）。
        // 这里必须用 Prop 直取原文：StructuralProp 把一切 {绑定} 按默认值处理（结构性属性
        // 的通用立场），而 Repeat 本就随数据变化整段重建、列数在 Rebuild 里重解析是安全的
        // （这不违背那条立场）。旧实现错用 StructuralProp —— 绑定被当场剥掉，绑定列数
        // 整条路径是死代码，数据看板一直按线性渲染（默认 1 列时恰好看不出来）。
        var columnsRaw = Prop(node, "columns");
        var columnsIsBinding = columnsRaw.Length >= 2 && columnsRaw[0] == '{' && columnsRaw[^1] == '}';
        if (columnsIsBinding) columnsRaw = columnsRaw[1..^1];

        // 方形铺排（squareCells: true）：容器换 SquareUniformGrid——列距平分全宽、
        // 内容区边长 = min(列距, cellCap)（几何约束见该类注释；旧月度热力图同款语义）
        var squareCells = Prop(node, "squareCells") == "true";
        var cellCap = Num(Prop(node, "cellCap"), 0);

        // 方形铺排（squareCells）：列距始终平分全宽，格子内容是 min(列距, cellCap) 的正方形
        // —— 月度热力图旧实现 SizeChanged 里 clamp(w/7 − margin×2, …, MaxCell) 的落点，
        // 运算归渲染器（ADR-0017 §1），YAML 仍零运算。cap 含子项 margin（0 = 不封顶）。
        // 列容器选型/换装拆到 RepeatColumnHost —— 本文件在巨类基线上，只减不增。
        var colHost = new RepeatColumnHost(
            StructuralProp(node, "squareCells", here) == "true",
            Num(StructuralProp(node, "cellCap", here), 0),
            StructuralProp(node, "orientation", here), here, Log);

        // 字面列数：现在就定形；绑定列数：每次 Rebuild 重解析（见上）
        if (!columnsIsBinding)
        {
            var spec0 = columnsRaw;
            // Repeat 的 columns 语义是"等宽列数"；混合列宽对它没有意义（UniformGrid 只有等宽），记日志不静默
            if (spec0.Length > 0 && !double.TryParse(spec0.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                Log($"{here}.columns 的混合列宽 '{spec0}' 对 Repeat 没有意义（它只会等宽铺开）—— 已按线性排列处理");
                spec0 = "";
            }
            colHost.Apply((int)Num(spec0, 0));
        }
        var spacing = Num(StructuralProp(node, "spacing", here), 0);
        var asName = node.RepeatAs ?? "";
        var srcPath = node.RepeatSource ?? "";

        // 自己之后的这段重求值动作属于本子树（重建时整段替换）
        var mark = 0;
        var subtree = 0;

        void Rebuild()
        {
            if (subtree > 0) ctx.Rebinders.RemoveRange(mark, subtree);
            subtree = 0;

            // 绑定列数：每次重建重解析（用户改列数 → 数据源换值 → Changed → 这里换容器）。
            // Apply 内部"容器已是目标类型只改列数"，首渲染（Current 尚是 StackPanel）也会正确换装
            // —— 旧条件在首渲染时永不命中（潜伏缺陷：绑定列数第一帧按线性渲染）。
            if (columnsIsBinding)
            {
                int cols = 0;
                if (ctx.Resolve(columnsRaw, out var cv))
                {
                    var csv = cv?.ToString() ?? "";
                    if (csv.Length > 0 && !double.TryParse(csv.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                        Log($"{here}.columns 的混合列宽 '{csv}' 对 Repeat 没有意义 —— 已按线性排列处理");
                    else cols = (int)Num(csv, 0);
                }
                colHost.Apply(cols);
            }
            var panel = colHost.Current;
            panel.Children.Clear();

            if (asName.Length == 0 || srcPath.Length == 0)
            {
                Log($"{here} 的 repeat 缺 source/as —— 校验器本该拦下");
                return;
            }
            if (node.Children.Count == 0)
            {
                Log($"{here} 是容器却没有子节点（模板缺失）");
                return;
            }
            if (ctx.Data == null || !ctx.Data.TryGetItems(srcPath, out var items))
            {
                Log($"{here} 的 repeat.source '{srcPath}' 取不到集合（数据源未提供）");
                return;
            }

            var before = ctx.Rebinders.Count;
            for (var i = 0; i < items.Count; i++)
            {
                var itemCtx = ctx.WithScope(asName, items[i]);
                var parts = new List<UIElement>();
                for (var k = 0; k < node.Children.Count; k++)
                {
                    var el = RenderNode(node.Children[k], itemCtx, source, $"{here}[{i}].children[{k}]");
                    if (el != null) parts.Add(el);
                }
                if (parts.Count == 0) continue;

                // 一个模板里有多个子节点时，包一层让"每一项 = 一个元素"，
                // 间距才作用在项与项之间而不是项内部
                UIElement item = parts.Count == 1 ? parts[0] : Wrap(parts, spacing);
                if (spacing > 0 && i < items.Count - 1) ApplyGap(item, spacing, last: false, horizontal: false);
                panel.Children.Add(item);
            }
            subtree = ctx.Rebinders.Count - before;
        }

        ctx.Rebinders.Add(Rebuild);      // 集合变了要重建；按下标迭代，所以插在自己后面是安全的
        mark = ctx.Rebinders.Count;
        Rebuild();
        ApplyCommon(colHost.Current, node, ctx, here);
        return colHost.Current;
    }
}
