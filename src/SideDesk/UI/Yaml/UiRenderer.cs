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
public static partial class UiRenderer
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
        { "Stack", "Grid", "Section", "Repeat", "Box", "Text", "Icon", "Meter", "MetricCard", "Button", "Toggle", "SignalLightBoard", "Carousel", "RatioBar", "PieChart", "PomodoroTimer", "StickyBoard", "DeskNoteBoard", "TodoBoard", "WebView", "ClipboardBoard", "ClipboardHistoryBoard", "CheckInBoard", "EmployeeBoard", "PluginHost", "FriendBoard", "TimerBoard", "CountdownBoard", "FileAreaBoard", "List", "Badge", "CalendarGrid", "FileDrop", "Markdown", "Collapsible" };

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


    // ---------- 节点分派 ----------

    private static UIElement? RenderNode(UiNode node, Ctx ctx, string source, string path)
    {
        // if：布尔路径，**构建时求值一次**。不进重求值表 —— 条件切换意味着集合增删，
        // 那类变化走宿主的全量重建（RenderPanels），不走值更新。
        if (node.If is { Length: > 0 } ifPath)
        {
            if (!ctx.Resolve(ifPath, out var cond) || !string.Equals(cond?.ToString(), "true", StringComparison.Ordinal))
                return null;
        }

        var here = $"{path}({node.Type})";
        return node.Type switch
        {
            // 预设节点（ADR-0022 §3）：展开骨架后按普通节点递归渲染（展开在 UiHostNodes partial）
            "Preset" => RenderPreset(node, ctx, source, path),
            "Stack" => RenderStack(node, ctx, source, here),
            "Grid" => RenderGrid(node, ctx, source, here),
            "Section" => RenderSection(node, ctx, source, here),
            "Box" => RenderBox(node, ctx, source, here),
            "SignalLightBoard" or "Carousel" or "RatioBar" or "PieChart" or "PomodoroTimer" or "StickyBoard" or "DeskNoteBoard" or "TodoBoard" or "WebView" or "ClipboardBoard" or "ClipboardHistoryBoard" or "CheckInBoard" or "EmployeeBoard" or "PluginHost" or "FriendBoard" or "TimerBoard" or "CountdownBoard" or "FileAreaBoard" or "List" or "Badge" or "CalendarGrid" or "FileDrop" or "Markdown" or "Collapsible" or "Preset"
                => RenderHostNode(node, ctx, source, path, here),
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

    /// <summary>把多个子元素包进一个纵向 StackPanel，间距只作用在项与项之间（Box/Repeat 共用）。</summary>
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
        // emoji: true → Emoji.Wpf.TextBlock（彩色 emoji）。**这是构建期决定**（选哪个控件），
        // 与 wrap/trim 同类，故走 StructuralProp：写成绑定会记日志，而不是静默退化成普通 TextBlock。
        //
        // 为什么 opt-in 而不是一律换掉：① 已验收卡片（每日活跃/系统监控/屏幕时长…）的渲染路径要
        // 逐像素不变；② Emoji.Wpf.TextBlock **遮蔽**了 Text 依赖属性（自有同名 DP），写基类那个
        // 属性不会上屏 —— 文本必须经 writeText 回调落到控件自己的属性上（见 ApplyTextProps）。
        if (StructuralProp(node, "emoji", here) == "true")
        {
            var emojiTb = new Emoji.Wpf.TextBlock();
            ApplyTextProps(node, ctx, here, emojiTb, v => emojiTb.Text = v);
            return emojiTb;
        }
        var tb = new TextBlock();
        ApplyTextProps(node, ctx, here, tb, v => tb.Text = v);
        return tb;
    }

    /// <summary>
    /// Text 的属性应用（两种文本控件共用）。<paramref name="writeText"/> 由调用方给 ——
    /// <see cref="Emoji.Wpf.TextBlock"/> 遮蔽了 <c>Text</c> 依赖属性，只有调用方知道该写到哪个属性上。
    /// </summary>
    private static void ApplyTextProps(UiNode node, Ctx ctx, string here, TextBlock tb, Action<string> writeText)
    {
        ApplyValueSlot(node, "text", ctx, here, writeText);
        ApplyBrush(node, "color", ctx, tb, TextBlock.ForegroundProperty, TextColorFallback(node, ctx));
        ApplyFontSize(node, "size", ctx, tb, TextBlock.FontSizeProperty, TextSizeFallback(node, ctx));
        if (Prop(node, "wrap") == "true") tb.TextWrapping = TextWrapping.Wrap;
        if (Prop(node, "trim") == "true") tb.TextTrimming = TextTrimming.CharacterEllipsis;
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
        ApplyBrush(node, "fg", ctx, btn, Control.ForegroundProperty, ctx.Reg.DefaultFor("MetricCard", "fg") ?? DefaultTextColor);
        ApplyFontSize(node, "size", ctx, btn, Control.FontSizeProperty, ctx.Reg.DefaultFor("MetricCard", "size"));

        // click 可选：声明了才接（如系统监控的网络卡在 实时速率/今日总流量 间切换）；未声明保持纯展示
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
}
