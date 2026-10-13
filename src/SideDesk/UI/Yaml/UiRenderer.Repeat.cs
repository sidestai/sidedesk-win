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

        // 虚拟化容器（#657 批 2）：只在**没声明列排布**且**给了有界高度**时才换装。
        // 列排布（UniformGrid/SquareUniformGrid）不虚拟化 —— 那是"一次铺满 N 列"的语义，
        // 与"按视口实现前几项"直接冲突，两者同给时按普通排列处理并记日志（不静默降级）。
        var wantVirtual = StructuralProp(node, "virtualize", here) == "true";
        var virtualHeight = Num(StructuralProp(node, "height", here), 0);
        var linear = !columnsIsBinding && columnsRaw.Length == 0 && !squareCells;
        RepeatVirtualHost? virt = null;
        if (wantVirtual)
        {
            if (!linear)
                Log($"{here}.virtualize 与列排布（columns/squareCells）互斥，已按普通排列处理");
            else if (virtualHeight <= 0)
                Log($"{here}.virtualize 需要 height（有界高度才会虚拟化），已按普通排列处理");
            else
                virt = new RepeatVirtualHost(StructuralProp(node, "orientation", here), virtualHeight);
        }

        // 容器统一出口：换装与否对下面的重建逻辑透明
        FrameworkElement Container() => virt != null ? virt.Host : colHost.Current;
        void AddItem(UIElement el)
        {
            if (virt != null) virt.Add(el);
            else colHost.Current.Children.Add(el);
        }
        void ClearItems()
        {
            if (virt != null) virt.Clear();
            else colHost.Current.Children.Clear();
        }

        // 自己之后的这段重求值动作属于本子树（重建时整段替换）
        var mark = 0;
        var subtree = 0;

        // 增量追加的状态（#657 批 2）：上一帧的项列表 / 容器 / 末个元素。
        // 会话式卡片是"高频往尾巴上追加"，每次整段重建在千条级就抖了。
        IReadOnlyList<IUiDataSource>? lastItems = null;
        UIElement? lastTail = null;
        UIElement? lastPanel = null;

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
            var panel = Container();

            // 注：清空**不在这里**做——增量路径下清空等于白做增量（#657 批 2）。
            // 早退（缺 source/as、模板缺失、取不到集合）时保留原样，由校验器负责不让这些形态上线。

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

            // ---- 增量判定（#657 批 2）----
            // 只认一种情况：**容器没换 + 旧快照逐项同引用地是新列表的前缀** → 只渲染尾巴。
            // 其余一律整段重建（数据源每次新造包装对象是常态，那时 identity 比较必然失败，
            // 退回旧行为 —— 所以这条是"源行为稳定才生效"的优化，不是新的正确性依赖）。
            int AppendFrom()
            {
                if (lastItems == null || !ReferenceEquals(lastPanel, panel) || lastItems.Count > items.Count)
                    return 0;
                for (var i = 0; i < lastItems.Count; i++)
                    if (!ReferenceEquals(lastItems[i], items[i])) return 0;
                return lastItems.Count;
            }

            // 从 from 起渲染剩下的项（增量路径 from = 已渲染数；全量路径 from = 0）
            void RenderItems(int from)
            {
                for (var i = from; i < items.Count; i++)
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
                    AddItem(item);
                    lastTail = item;
                }
            }

            var appendFrom = AppendFrom();
            if (appendFrom > 0)
            {
                // 上一帧的末项不再是末项：把它的下边距补上（否则追加的项会贴着它）
                if (spacing > 0 && lastTail != null) ApplyGap(lastTail, spacing, last: false, horizontal: false);
            }
            else
            {
                // 清掉自己那段的旧重求值动作（否则每变一次就多积一批指向已丢弃元素的闭包）
                if (subtree > 0) ctx.Rebinders.RemoveRange(mark, subtree);
                subtree = 0;
                ClearItems();
            }

            RenderItems(appendFrom);
            lastItems = new List<IUiDataSource>(items);   // **快照**：源可能返回活列表，直接存会把后续追加也算成"已渲染"
            lastPanel = panel;
            // 本子树占的闭包数：全量路径从 before 起算（之前的已被 RemoveRange 摘掉）；
            // 增量路径没摘过，整段子树从 mark 起算。
            subtree = appendFrom > 0 ? ctx.Rebinders.Count - mark : ctx.Rebinders.Count - before;
        }

        ctx.Rebinders.Add(Rebuild);      // 集合变了要重建；按下标迭代，所以插在自己后面是安全的
        mark = ctx.Rebinders.Count;
        Rebuild();
        ApplyCommon(Container(), node, ctx, here);
        return Container();
    }
}
