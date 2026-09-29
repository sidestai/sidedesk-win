using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace SideDesk.UI.Yaml;

/// <summary>
/// 把卡片声明渲染成 WPF 元素（ADR-0017）。
///
/// <para><b>三条不变式</b>：</para>
/// <list type="number">
/// <item><b>取色/取字号一律经 <c>SetResourceReference</c> + 注册表里的键</b> —— 代码里不出现
/// <c>"BrushTextMuted"</c> 这类字面量，也不出现任何数值写死的字号。这是
/// <c>check-theme-coupling</c>「新文件耦合额度为 0」的兑现方式，不是绕开它（ADR-0017 §4）。
/// <b>注意连注释都不能出现那些模式</b>：该门禁按纯文本扫，注释里的反例一样计数（本条即为此改过）。</item>
/// <item><b>未实现的节点类型报错，不静默跳过</b> —— 静默跳过会让卡片少渲染一块而无人发现。
/// <see cref="RenderableTypes"/> 与 <c>nodes.v1.json</c> 由权威道的漂移锁钉死。</item>
/// <item><b>取不到绑定路径时渲染成空 + 记 Debug 日志并点名</b> —— 不抛（一个缺字段的数据源不该让整张卡崩），
/// 也绝不静默（否则就是"看着有数据其实是空的"）。</item>
/// </list>
/// </summary>
public static class UiRenderer
{
    /// <summary>
    /// 已实现的节点类型。**必须与 <c>nodes.v1.json</c> 的 <c>nodes</c> 集合逐字相等** ——
    /// 权威道的漂移锁会断言这一点。新增节点 = 同时改这里与注册表（ADR-0017 §5）。
    /// </summary>
    /// <summary>
    /// 文本类槽位省略颜色时的默认语义名。**别删也别改成字面量** ——
    /// 它必须仍在 tokens.v1.json 里，才满足 ADR-0017 §4 的"单一取色出口"
    /// 与 ADR-0012 的 P6（"元素前景色必须挂主题资源"）。
    /// </summary>
    private const string DefaultTextColor = "text.main";

    /// <summary>
    /// **强调类**槽位省略时的默认语义名。<c>Meter</c> 的 <c>color</c> 是进度条填充、
    /// <c>MetricCard</c> 的 <c>color</c> 是卡片底色 —— 二者省略时该得到的是强调色，
    /// 不是正文色（迁移前的 <c>CreateMetricCard</c> 底色就是 <c>BrushAccent</c>，
    /// 逐像素比对也要求这个默认值与它一致）。所以默认值**按槽位语义分两类**，不是全局一个。
    /// </summary>
    private const string DefaultAccentColor = "accent";

    public static readonly IReadOnlySet<string> RenderableTypes =
        new HashSet<string>(StringComparer.Ordinal)
        { "Stack", "Grid", "Section", "Repeat", "Box", "Text", "Icon", "Meter", "MetricCard", "Button", "Toggle" };

    // 日志分类 ui.yaml 须登记在 docs/registry.json 的 logCategories。
    // 分类名**必须写成调用点的字面量**（不能用 const 中转）：check-registry 的分类检测
    // 是 RuntimeLog.XXX("名字", ...) 的正则，间接引用会让它看不见，于是注册表那条
    // 反过来被判成"注册表有而代码未用（死分类清理）"。这是一次实际的踩坑。

    /// <summary>
    /// 渲染一份声明。<paramref name="data"/> 可为 <c>null</c>（纯静态卡片）；
    /// <paramref name="actions"/> 同理（无交互卡片）。
    /// </summary>
    public static UiCardView Build(UiDocument doc, UiRegistries reg,
                                   IUiDataSource? data, IUiActionHost? actions)
    {
        var ctx = new Ctx(reg, data, actions);
        var element = RenderNode(doc.Root, ctx, doc.Source, "body");

        if (element == null)
            throw new InvalidOperationException($"{doc.Source}: 根节点渲染失败（单元素卡片不能没有内容）");

        // 数据变化 → 重跑全部绑定求值。事件可能在后台线程（如 SystemMetricsService），
        // 故必须切回元素的 Dispatcher —— 否则赋值会撞 WPF 的线程亲和性检查。
        Action? handler = null;
        if (data != null && ctx.Rebinders.Count > 0)
        {
            handler = () =>
            {
                if (element.Dispatcher.CheckAccess()) Rerun(ctx);
                else element.Dispatcher.BeginInvoke(new Action(() => Rerun(ctx)));
            };
            data.Changed += handler;
        }

        return new UiCardView(element, () =>
        {
            if (data != null && handler != null) data.Changed -= handler;
        }, doc);
    }

    /// <summary>
    /// 重跑全部重求值动作。
    ///
    /// <para><b>按下标而不是 foreach</b>：<c>Repeat</c> 的重建会**改动**这个列表（清掉自己那段的旧动作、
    /// 重渲染后再追加）。foreach 会在枚举中改动集合时抛异常。</para>
    /// </summary>
    private static void Rerun(Ctx ctx)
    {
        for (var i = 0; i < ctx.Rebinders.Count; i++)
        {
            try { ctx.Rebinders[i](); }
            catch (Exception ex) { Log($"绑定求值失败：{ex.Message}"); }
        }
    }

    // ---------- 渲染上下文 ----------

    private sealed class Ctx
    {
        private readonly List<Action> _rebinders;
        private readonly List<(string Name, IUiDataSource Source)> _scopes;

        public Ctx(UiRegistries reg, IUiDataSource? data, IUiActionHost? actions,
                   List<Action>? rebinders = null,
                   List<(string Name, IUiDataSource Source)>? scopes = null)
        {
            Reg = reg;
            Data = data;
            Actions = actions;
            _rebinders = rebinders ?? new List<Action>();
            _scopes = scopes ?? new List<(string, IUiDataSource)>();
        }

        public UiRegistries Reg { get; }
        public IUiDataSource? Data { get; }
        public IUiActionHost? Actions { get; }

        /// <summary>数据变化时重跑的动作（每个绑定一处）</summary>
        public List<Action> Rebinders => _rebinders;

        /// <summary>当前作用域栈（内层在末尾）</summary>
        public IReadOnlyList<(string Name, IUiDataSource Source)> Scopes => _scopes;

        /// <summary>
        /// 进入一层作用域（<c>Repeat</c> 的每一项）。**共享同一份重求值登记表** ——
        /// 否则子节点里登记的绑定不会随数据变化被重跑。
        /// </summary>
        public Ctx WithScope(string name, IUiDataSource source)
        {
            var scopes = new List<(string, IUiDataSource)>(_scopes) { (name, source) };
            return new Ctx(Reg, Data, Actions, _rebinders, scopes);
        }

        /// <summary>
        /// 解析绑定路径：<c>as.field</c> 从**内层**作用域找 <c>as</c>（内层遮蔽外层）；
        /// 不匹配任何作用域则问卡片级数据源。
        /// </summary>
        public bool Resolve(string path, out object? value)
        {
            for (var i = _scopes.Count - 1; i >= 0; i--)
            {
                var (name, src) = _scopes[i];
                if (path.Length > name.Length + 1
                    && path.StartsWith(name, StringComparison.Ordinal)
                    && path[name.Length] == '.')
                {
                    return src.TryGet(path[(name.Length + 1)..], out value);
                }
            }
            if (Data != null) return Data.TryGet(path, out value);
            value = null;
            return false;
        }
    }

    // ---------- 节点分派 ----------

    private static UIElement? RenderNode(UiNode node, Ctx ctx, string source, string path)
    {
        var here = $"{path}({node.Type})";
        return node.Type switch
        {
            "Stack" => RenderStack(node, ctx, source, here),
            "Grid" => RenderGrid(node, ctx, source, here),
            "Section" => RenderSection(node, ctx, source, here),
            "Box" => RenderBox(node, ctx, source, here),
            "Repeat" => RenderRepeat(node, ctx, source, here),
            "Text" => RenderText(node, ctx, source, here),
            "Icon" => RenderIcon(node, ctx),
            "Meter" => RenderMeter(node, ctx, here),
            "MetricCard" => RenderMetricCard(node, ctx, source, here),
            "Button" => RenderButton(node, ctx, source, here),
            "Toggle" => RenderToggle(node, ctx, source, here),
            _ => throw new InvalidOperationException(
                $"{source}: {here} 的节点类型 '{node.Type}' 没有渲染实现。" +
                $"已实现：{string.Join('/', RenderableTypes.OrderBy(x => x, StringComparer.Ordinal))}" +
                "（未实现的应留在 nodes.v1.json 的 reserved.planned 里）")
        };
    }

    // ---------- 各节点 ----------

    /// <summary>线性容器。间距由容器给（最后一个孩子不加下边距）—— 让"布局间距"只有一个来源，
    /// 不与组件自带的边距互相叠加。</summary>
    private static UIElement RenderStack(UiNode node, Ctx ctx, string source, string here)
    {
        var panel = new StackPanel
        {
            Orientation = StructuralProp(node, "orientation", here) == "horizontal"
                ? Orientation.Horizontal : Orientation.Vertical
        };
        var spacing = Num(StructuralProp(node, "spacing", here), 0);
        var kids = RenderChildren(node, ctx, source, here);
        for (var i = 0; i < kids.Count; i++)
        {
            ApplyGap(kids[i], spacing, last: i == kids.Count - 1,
                     horizontal: panel.Orientation == Orientation.Horizontal);
            panel.Children.Add(kids[i]);
        }
        ApplyCommon(panel, node, ctx, here);
        return panel;
    }

    /// <summary>
    /// 网格。两形态：<c>columns: 7</c> 是等宽列数（<c>UniformGrid</c>）；
    /// <c>columns: "52,auto,*"</c> 是混合列宽（真 <c>Grid</c> + <c>ColumnDefinitions</c>）。
    /// 后者是为每日活跃的"日期标签 / 色条 / 时长"这种一行三段布局加的。
    /// </summary>
    private static UIElement RenderGrid(UiNode node, Ctx ctx, string source, string here)
    {
        var spec = StructuralProp(node, "columns", here);
        var gap = Num(StructuralProp(node, "gap", here), 0);
        var kids = RenderChildren(node, ctx, source, here);

        // 单数字 ⇒ 等宽
        if (spec.Length == 0 || IsPlainNumber(spec))
        {
            var cols = (int)Num(spec, 1);
            var ug = new UniformGrid { Columns = cols < 1 ? 1 : cols };
            for (var i = 0; i < kids.Count; i++)
            {
                ApplyGap(kids[i], gap, last: (i + 1) % ug.Columns == 0 || i == kids.Count - 1, horizontal: true);
                ug.Children.Add(kids[i]);
            }
            ApplyCommon(ug, node, ctx, here);
            return ug;
        }

        // 混合列宽
        var parts = spec.Split(',');
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var p in parts)
        {
            var t = p.Trim();
            var w = t == "auto" ? GridLength.Auto
                  : t == "*" ? new GridLength(1, GridUnitType.Star)
                  : new GridLength(Num(t, 0));
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        }
        for (var i = 0; i < kids.Count; i++)
        {
            Grid.SetColumn(kids[i], i % grid.ColumnDefinitions.Count);
            ApplyGap(kids[i], gap, last: (i + 1) % grid.ColumnDefinitions.Count == 0 || i == kids.Count - 1,
                     horizontal: true);
            grid.Children.Add(kids[i]);
        }
        ApplyCommon(grid, node, ctx, here);
        return grid;
    }

    /// <summary>
    /// 带外观的容器：底色/圆角/边框/尺寸/对齐/不透明度/提示。
    /// 多个子节点时包一层 StackPanel（<c>Border.Child</c> 只收一个）。
    /// </summary>
    private static UIElement RenderBox(UiNode node, Ctx ctx, string source, string here)
    {
        var box = new Border();
        ApplyValueSlot(node, "width", ctx, here, v => box.Width = Num(v, double.NaN));
        ApplyValueSlot(node, "height", ctx, here, v => box.Height = Num(v, double.NaN));
        ApplyRadius(node, "radius", ctx, box);
        ApplyBrush(node, "color", ctx, box, Border.BackgroundProperty, null);
        ApplyBrush(node, "border", ctx, box, Border.BorderBrushProperty, null);
        ApplyValueSlot(node, "borderWidth", ctx, here, v => box.BorderThickness = new Thickness(Num(v, 0)));

        // tip 是文本槽位，可绑定
        ApplyValueSlot(node, "tip", ctx, here, v => box.ToolTip = v);

        var kids = RenderChildren(node, ctx, source, here);
        if (kids.Count == 1) box.Child = kids[0];
        else if (kids.Count > 1) box.Child = Wrap(kids, 0);

        ApplyCommon(box, node, ctx, here);
        return box;
    }

    /// <summary>圆角槽位：语义名 → 资源键 → <c>SetResourceReference</c></summary>
    private static void ApplyRadius(UiNode node, string prop, Ctx ctx, FrameworkElement el)
        => ApplyTokenSlot(node, prop, ctx, el, "radius", null, key =>
            el.SetResourceReference(Border.CornerRadiusProperty, key));

    /// <summary>
    /// 通用版面属性：边距、水平/垂直对齐、不透明度。**各节点共用** ——
    /// 否则同一份 YAML 里换个容器，这几个属性就静默失效了。
    /// </summary>
    private static void ApplyCommon(FrameworkElement el, UiNode node, Ctx ctx, string here)
    {
        ApplyValueSlot(node, "margin", ctx, here, v => el.Margin = ParseThickness(v));
        ApplyValueSlot(node, "align", ctx, here, v =>
        {
            el.HorizontalAlignment = v switch
            {
                "left" => HorizontalAlignment.Left,
                "center" => HorizontalAlignment.Center,
                "right" => HorizontalAlignment.Right,
                "stretch" => HorizontalAlignment.Stretch,
                _ => el.HorizontalAlignment
            };
        });
        ApplyValueSlot(node, "alignV", ctx, here, v =>
        {
            el.VerticalAlignment = v switch
            {
                "top" => VerticalAlignment.Top,
                "center" => VerticalAlignment.Center,
                "bottom" => VerticalAlignment.Bottom,
                "stretch" => VerticalAlignment.Stretch,
                _ => el.VerticalAlignment
            };
        });
        ApplyValueSlot(node, "opacity", ctx, here, v => el.Opacity = Num(v, 1));
    }

    /// <summary>"左,上,右,下" 或单个数字（四边相同）</summary>
    private static Thickness ParseThickness(string v)
    {
        var parts = v.Split(',');
        if (parts.Length == 1) { var n = Num(parts[0], 0); return new Thickness(n); }
        if (parts.Length != 4) { Log($"边距 '{v}' 不是数字或四段，按 0 处理"); return new Thickness(0); }
        return new Thickness(Num(parts[0], 0), Num(parts[1], 0), Num(parts[2], 0), Num(parts[3], 0));
    }

    private static bool IsPlainNumber(string v) =>
        double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    /// <summary>带小标题的分组。标题的颜色与字号**由声明给出**（labelColor / labelSize）——
    /// 渲染器不替声明决定外观，否则同一份 YAML 在不同卡片上会长得不一样。</summary>
    private static UIElement RenderSection(UiNode node, Ctx ctx, string source, string here)
    {
        var panel = new StackPanel();
        var header = new Emoji.Wpf.TextBlock();
        ApplyValueSlot(node, "label", ctx, here, v => header.Text = v);
        ApplyBrush(node, "labelColor", ctx, header, TextBlock.ForegroundProperty, DefaultTextColor);
        ApplyFontSize(node, "labelSize", ctx, header, TextBlock.FontSizeProperty);
        header.Margin = new Thickness(4, 2, 4, 2);
        panel.Children.Add(header);

        foreach (var el in RenderChildren(node, ctx, source, here)) panel.Children.Add(el);
        return panel;
    }

    /// <summary>图标。<c>glyph</c> 是唯一的字面量文本槽位（不翻译，ADR-0017 §3）。</summary>
    private static UIElement RenderIcon(UiNode node, Ctx ctx)
    {
        var tb = new Emoji.Wpf.TextBlock { Text = Prop(node, "glyph") };
        ApplyBrush(node, "color", ctx, tb, TextBlock.ForegroundProperty, DefaultTextColor);
        ApplyFontSize(node, "size", ctx, tb, TextBlock.FontSizeProperty);
        return tb;
    }

    /// <summary>数值条。<c>value</c>/<c>max</c> 来自 <c>bind</c>（不是 props）—— 有意如此：
    /// 它们永远是数据，不该被写成字面量。</summary>
    private static UIElement RenderMeter(UiNode node, Ctx ctx, string here)
    {
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100 };
        ApplyValueSlot(node, "height", ctx, here, v => bar.Height = Num(v, 6));
        ApplyBrush(node, "color", ctx, bar, Control.ForegroundProperty, DefaultAccentColor);
        BindProp(node, "value", ctx, here, v => bar.Value = Num(v, 0));
        BindProp(node, "max", ctx, here, v =>
        {
            var max = Num(v, 100);
            bar.Maximum = max <= 0 ? 100 : max;
        });
        return bar;
    }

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
        var columnsSpec = StructuralProp(node, "columns", here);
        // Repeat 的 columns 语义是"等宽列数"，与 Grid 共用 columnSpec kind 是为了满足
        // "同名属性 kind 一致"那条漂移锁（快道的全局表要求它）；但**混合列宽**（"52,auto,*"）
        // 对 Repeat 没有意义 —— UniformGrid 只有等宽。拿到就记日志并按线性排列处理，不静默。
        if (columnsSpec.Length > 0 && !double.TryParse(columnsSpec.Trim(),
                NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            Log($"{here}.columns 的混合列宽 '{columnsSpec}' 对 Repeat 没有意义（它只会等宽铺开）—— 已按线性排列处理");
            columnsSpec = "";
        }
        var columns = (int)Num(columnsSpec, 0);
        Panel panel = columns > 0
            ? new UniformGrid { Columns = columns }
            : new StackPanel
            {
                Orientation = StructuralProp(node, "orientation", here) == "horizontal"
                    ? Orientation.Horizontal : Orientation.Vertical
            };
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
        ApplyCommon(panel, node, ctx, here);
        return panel;
    }

    private static UIElement Wrap(List<UIElement> parts, double spacing)
    {
        var box = new StackPanel();
        for (var i = 0; i < parts.Count; i++)
        {
            if (spacing > 0 && i < parts.Count - 1) ApplyGap(parts[i], spacing, last: false, horizontal: false);
            box.Children.Add(parts[i]);
        }
        return box;
    }

    private static UIElement RenderText(UiNode node, Ctx ctx, string source, string here)
    {
        var tb = new TextBlock();
        ApplyValueSlot(node, "text", ctx, here, v => tb.Text = v);
        ApplyBrush(node, "color", ctx, tb, TextBlock.ForegroundProperty, DefaultTextColor);
        ApplyFontSize(node, "size", ctx, tb, TextBlock.FontSizeProperty);
        if (Prop(node, "wrap") == "true") tb.TextWrapping = TextWrapping.Wrap;
        ApplyValueSlot(node, "weight", ctx, here, v =>
        {
            tb.FontWeight = v switch
            {
                "semibold" => FontWeights.SemiBold,
                "bold" => FontWeights.Bold,
                "normal" => FontWeights.Normal,
                _ => tb.FontWeight
            };
        });
        // textAlign 是**文本在自身框内**的对齐，与 align（元素在容器里）不是一回事
        ApplyValueSlot(node, "textAlign", ctx, here, v =>
        {
            tb.TextAlignment = v switch
            {
                "center" => TextAlignment.Center,
                "right" => TextAlignment.Right,
                "justify" => TextAlignment.Justify,
                "left" => TextAlignment.Left,
                _ => tb.TextAlignment
            };
        });
        ApplyCommon(tb, node, ctx, here);
        return tb;
    }

    private static UIElement RenderButton(UiNode node, Ctx ctx, string source, string here)
    {
        var btn = new Button
        {
            Cursor = System.Windows.Input.Cursors.Hand,
            // 与原 BuildUsageStatsWidget 的字面量逐项一致（Height 28 / 外边距 0,3,0,3）——
            // P1 的验收是"外观人工逐项核对"，而迁移只应改"内容从哪来"。
            Height = 28,
            Margin = new Thickness(0, 3, 0, 3)
        };
        ApplyValueSlot(node, "label", ctx, here, v => btn.Content = v);
        ApplyBrush(node, "color", ctx, btn, Control.ForegroundProperty, null);
        ApplyFontSize(node, "size", ctx, btn, Control.FontSizeProperty);
        if (Prop(node, "enabled") is { Length: > 0 } en) btn.IsEnabled = en == "true";

        if (node.Events.TryGetValue("click", out var action))
        {
            btn.Click += (_, _) =>
            {
                if (ctx.Actions == null || !ctx.Actions.TryInvoke(action))
                    Log($"{here} 的动作 '{action}' 未注册（宿主未提供或名字拼错）");
            };
        }
        return btn;
    }

    private static UIElement RenderToggle(UiNode node, Ctx ctx, string source, string here)
    {
        var cb = new CheckBox { Cursor = System.Windows.Input.Cursors.Hand };
        ApplyValueSlot(node, "label", ctx, here, v => cb.Content = v);
        ApplyFontSize(node, "size", ctx, cb, Control.FontSizeProperty);
        if (node.Events.TryGetValue("change", out var action))
        {
            cb.Click += (_, _) =>
            {
                if (ctx.Actions == null || !ctx.Actions.TryInvoke(action))
                    Log($"{here} 的动作 '{action}' 未注册（宿主未提供或名字拼错）");
            };
        }
        return cb;
    }

    /// <summary>
    /// 指标卡：原 <c>NativeModePanel.CreateMetricCard</c> 的声明式等价物。
    ///
    /// <para><b>视觉逐项对齐原实现</b>（Height 28 / Padding 2 / Bold / 拉伸居中 / 左右 4 边距），
    /// 因为 P1 的验收包含"外观人工逐项核对"——迁移只应改变"内容从哪来"，不该改外观。
    /// 字号走 token 表而非原来的字面量 <c>12</c>。</para>
    ///
    /// <para>⚠️ 原实现是 <c>Background=BrushAccent</c> + <c>Foreground=BrushTextMain</c>。
    /// tokens 表里另有 <c>text.onAccent</c>（= <c>BrushAccentText</c>），语义上更像"强调底色上的文字"。
    /// **本次不改** —— 改了就是外观变更，属另一件事；此处只如实复现，并把观察记在这里。</para>
    /// </summary>
    private static UIElement RenderMetricCard(UiNode node, Ctx ctx, string source, string here)
    {
        var btn = new Button
        {
            Height = 28,
            Padding = new Thickness(2),
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(4, 2, 4, 2),   // 与原 CreateMetricCard 逐字一致
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        ApplyValueSlot(node, "text", ctx, here, v => btn.Content = v);
        ApplyValueSlot(node, "tip", ctx, here, v => btn.ToolTip = v);
        ApplyBrush(node, "color", ctx, btn, Control.BackgroundProperty, DefaultAccentColor);
        ApplyBrush(node, "fg", ctx, btn, Control.ForegroundProperty, DefaultTextColor);
        ApplyFontSize(node, "size", ctx, btn, Control.FontSizeProperty);
        return btn;
    }

    /// <summary>容器给孩子加间距。横向容器加右边距，纵向容器加下边距；最后一个不加。</summary>
    private static void ApplyGap(UIElement el, double gap, bool last, bool horizontal)
    {
        if (gap <= 0 || last || el is not FrameworkElement fe) return;
        fe.Margin = horizontal
            ? new Thickness(fe.Margin.Left, fe.Margin.Top, fe.Margin.Right + gap, fe.Margin.Bottom)
            : new Thickness(fe.Margin.Left, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom + gap);
    }

    private static List<UIElement> RenderChildren(UiNode node, Ctx ctx, string source, string here)
    {
        var result = new List<UIElement>();
        for (var i = 0; i < node.Children.Count; i++)
        {
            var el = RenderNode(node.Children[i], ctx, source, $"{here}.children[{i}]");
            if (el != null) result.Add(el);
        }
        return result;
    }

    // ---------- 取值：绑定 / i18n / 字面量 ----------

    private static string Prop(UiNode node, string name) =>
        node.Props.TryGetValue(name, out var v) ? v : "";

    /// <summary>
    /// **值槽位的统一取值入口**：<c>{path}</c> 走数据源（并登记重求值），<c>@key</c> 走 <c>Lang.T</c>，
    /// 否则按字面量。
    ///
    /// <para><b>所有"元素自身的值属性"都走这里</b>（文本、宽高、边框宽、不透明度、边距、对齐、粗细…）。
    /// 为什么必须如此：校验器对**每一个** kind 都放行绑定（<c>number</c>/<c>bool</c>/<c>choice</c> 的
    /// 判据都是 <c>if (!isBinding &amp;&amp; …)</c>），若渲染器只让 textToken/token 槽位解析绑定，
    /// 那么 <c>weight: "{day.w}"</c> 这种声明就是**校验通过但静默不生效** —— 最难发现的一类问题。
    /// 这是 P2 加 `weight`/`opacity` 之类的数据驱动属性时暴露出来的。</para>
    ///
    /// <para><b>例外：结构性属性</b>（<c>columns</c>/<c>spacing</c>/<c>orientation</c>）不在此列 ——
    /// 它们决定容器的**构建方式**，一变就得整段重建（像 Repeat 那样）。它们只接受字面量，
    /// 且拿到绑定时会**记日志**而不是静默忽略。</para>
    /// </summary>
    private static void ApplyValueSlot(UiNode node, string prop, Ctx ctx, string here, Action<string> apply)
    {
        var raw = Prop(node, prop);
        if (raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}')
        {
            var path = raw[1..^1];
            void Eval()
            {
                if (ctx.Resolve(path, out var v)) apply(v?.ToString() ?? "");
                else { apply(""); Log($"{here}.{prop} 绑定路径 '{raw}' 取不到（数据源未提供）"); }
            }
            ctx.Rebinders.Add(Eval);
            Eval();
            return;
        }
        if (raw.Length >= 1 && raw[0] == '@') { apply(Framework.Lang.T(raw[1..])); return; }
        apply(raw);
    }

    /// <summary>
    /// 读 <c>bind:</c> 里的路径（值在加载时已去掉花括号）。**与 <see cref="BindText"/> 的区别**：
    /// <c>bind</c> 用于**没有字面量形态**的属性 —— 如 <c>Meter.value/max</c>，它们永远是数据，
    /// 写成字面量没有意义（注册表的 bindable 也据此声明）。未声明即不绑，不报错。
    /// </summary>
    private static void BindProp(UiNode node, string name, Ctx ctx, string here, Action<string> apply)
    {
        if (!node.Bind.TryGetValue(name, out var path) || path.Length == 0) return;
        void Eval()
        {
            if (ctx.Resolve(path, out var v)) apply(v?.ToString() ?? "");
            else { Log($"{here}.{name} 绑定路径 '{{{path}}}' 取不到（数据源未提供）"); }
        }
        ctx.Rebinders.Add(Eval);
        Eval();
    }

    /// <summary>
    /// 颜色槽位：语义名 → 资源键 → <c>SetResourceReference</c>（动态引用，随换肤生效）。
    ///
    /// <para><b>声明省略时用 <paramref name="fallback"/>，绝不落到"继承"</b>：
    /// 靠继承就是 ADR-0012 的 P6 坑（"宿主底色一变即破相"）。而 P6 的既有门禁
    /// （<c>check-style</c> 的 <c>new TextBlock\s*[\{{\r]</c> 正则）**看不见渲染器造的控件** ——
    /// 它只匹配对象初始化器写法，而这里是工厂方法 <c>new TextBlock()</c>。
    /// 所以这条覆盖必须放在渲染器里：**省略 = 取主题默认值，永不是"没设"**。</para>
    /// </summary>
    private static void ApplyBrush(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                   DependencyProperty target, string? fallback)
        => ApplyTokenSlot(node, prop, ctx, el, "brush", fallback, key =>
            el.SetResourceReference(target, key));

    /// <summary>
    /// 字号槽位。**必须传 DP**：<c>TextBlock.FontSizeProperty</c> 与 <c>Control.FontSizeProperty</c>
    /// 是两个不同的依赖属性，按 <c>Control</c> 收参会让 TextBlock 系编译不过。
    /// </summary>
    private static void ApplyFontSize(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                      DependencyProperty fontProperty)
        => ApplyTokenSlot(node, prop, ctx, el, "font", null, key =>
            el.SetResourceReference(fontProperty, key));

    /// <summary>
    /// token 槽位（颜色/字号/圆角）的**统一取值路径**。支持两种来源：
    /// <list type="bullet">
    /// <item>字面语义名（<c>color: accent</c>）—— 直接查表。</item>
    /// <item><b>绑定</b>（<c>color: "{day.level}"</c>）—— <b>语义名由数据给</b>。
    /// 这是 P2 才加上的：每日活跃的行色、日历的格子深浅、看板的条目色都是"数据算出来的"，
    /// 而**计算归数据源**（ADR-0017 §1：YAML 不做运算），所以数据源返回语义名、渲染器查表。
    /// 校验器早就允许这样（<c>CheckToken</c> 对绑定直接放行），缺的只是渲染器这一侧。</item>
    /// </list>
    ///
    /// <para>绑定时**登记重求值**：数据变了，颜色/字号要跟着变（否则就是"首帧对、之后不更新"）。</para>
    /// </summary>
    private static void ApplyTokenSlot(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                       string kind, string? fallback, Action<string> applyKey)
    {
        var raw = Prop(node, prop);
        if (raw.Length == 0) raw = fallback ?? "";
        // 未声明且**没有**默认值（fallback=null）⇒ 不设局部值，交给控件的隐式样式。
        // 这是有意留的口子：Button/Toggle 在 Controls.xaml 里有隐式样式，而那个样式
        // **本身就挂了主题资源**（绑定 AppSettings，会跟随换肤）—— 给它们设局部值反而会
        // 盖掉样式。判据是"这个控件有没有主题隐式样式"，不是"有没有写 color"。
        if (raw.Length == 0) return;

        void Apply(string semantic)
        {
            if (semantic.Length == 0) return;
            var key = ctx.Reg.ResourceKey(kind, semantic);
            if (key == null)
            {
                Log($"{el.GetType().Name}.{prop} 的 {kind} 语义名 '{semantic}' 不在 tokens.v1.json");
                return;
            }
            applyKey(key);
        }

        if (raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}')
        {
            var path = raw[1..^1];
            void Eval()
            {
                if (ctx.Resolve(path, out var v)) Apply(v?.ToString() ?? "");
                else Log($"{el.GetType().Name}.{prop} 的 {kind} 绑定 '{raw}' 取不到（数据源未提供）");
            }
            ctx.Rebinders.Add(Eval);
            Eval();
            return;
        }

        Apply(raw);
    }

    /// <summary>
    /// 字号槽位。**必须传 DP**：<c>TextBlock.FontSizeProperty</c> 与 <c>Control.FontSizeProperty</c>
    /// 是两个不同的依赖属性，按 <c>Control</c> 收参会让 TextBlock 系编译不过。
    /// </summary>

    /// <summary>
    /// 读一个**结构性**属性（决定容器怎么建：列数、间距、方向）。这类属性**不接受绑定** ——
    /// 一变就得整段重建（像 Repeat 那样），而目前没有卡片需要。**拿到绑定要记日志**：
    /// 静默按默认值处理会表现为"YAML 里写了但没生效"，那是最难查的一类。
    /// </summary>
    private static string StructuralProp(UiNode node, string prop, string here)
    {
        var v = Prop(node, prop);
        if (v.Length >= 2 && v[0] == '{' && v[^1] == '}')
        {
            Log($"{here}.{prop} 是结构性属性（决定容器怎么建），不支持绑定 '{v}' —— 已按默认值处理");
            return "";
        }
        return v;
    }

    private static double Num(string s, double fallback) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static void Log(string message) => Framework.RuntimeLog.Debug("ui.yaml", message);
}
