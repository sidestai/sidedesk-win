using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SideDesk.UI.Yaml;

/// <summary>
/// <see cref="UiRenderer"/> 的**宿主节点分派**（partial 拆分）：
/// 宿主自绘节点的统一分派（RenderHostNode）、预设展开（RenderPreset，ADR-0022 §3）、
/// Text 槽位回落（ADR-0022 §1/§2）、四个自绘节点的取值与分派，以及类型直通绑定入口 <c>ResolveTyped</c>。
///
/// <para><b>为什么拆</b>：check-ui-decoupling 对进基线的文件要求只减不增；
/// 每加一个自绘节点这里长一段 —— 宿主节点的分派本就是独立演进线。</para>
/// </summary>
public static partial class UiRenderer
{
    /// <summary>
    /// 宿主自绘节点 + 预设的**统一分派**（ADR-0017 §5 / ADR-0022 §3）：Renderer 侧只剩一行入口，
    /// 新节点在这里长 —— 巨类基线对 UiRenderer 只减不增，宿主节点的分派本就是独立演进线。
    /// </summary>
    private static UIElement? RenderHostNode(UiNode node, Ctx ctx, string source, string path, string here) => node.Type switch
    {
        "Preset" => RenderPreset(node, ctx, source, path),
        "SignalLightBoard" => RenderSignalLightBoard(node, ctx, here),
        "Carousel" => RenderCarousel(node, ctx, here),
        "RatioBar" => RenderRatioBar(node, ctx, here),
        "PieChart" => RenderPieChart(node, ctx, here),
        "PomodoroTimer" => RenderPomodoroTimer(node, ctx, here),
        "StickyBoard" => RenderStickyBoard(node, ctx, here),
        "DeskNoteBoard" => RenderDeskNoteBoard(node, ctx, here),
        "TodoBoard" => RenderTodoBoard(node, ctx, here),
        "WebView" => RenderWebView(node, ctx, here),
        "ClipboardBoard" => RenderClipboardBoard(node, ctx, here),
        "ClipboardHistoryBoard" => RenderClipboardHistoryBoard(node, ctx, here),
        "CheckInBoard" => RenderCheckInBoard(node, ctx, here),
        "EmployeeBoard" => RenderEmployeeBoard(node, ctx, here),
        "PluginHost" => RenderPluginHost(node, ctx, here),
        "FriendBoard" => RenderFriendBoard(node, ctx, here),
        "TimerBoard" => RenderTimerBoard(node, ctx, here),
        "CountdownBoard" => RenderCountdownBoard(node, ctx, here),
        "FileAreaBoard" => RenderFileAreaBoard(node, ctx, here),
        "List" => RenderList(node, ctx, source, here),
        "Badge" => RenderBadge(node, ctx, here),
        "CalendarGrid" => RenderCalendarGrid(node, ctx, here),
        "FileDrop" => RenderFileDrop(node, ctx, here),
        _ => null,   // 不可达：入口 switch 已白名单这几个
    };

    /// <summary>
    /// 预设展开与渲染（ADR-0022 §3）：参数 → 骨架占位符替换 → 递归 RenderNode。
    /// 规则：整值占位符 <c>{"param"}</c> 有参数 = 替换、无参数 = **丢掉整个 prop**（可选参数
    /// 语义，回落到节点默认值）；未知参数在展开时拒绝（校验器在先，这里是纵深防御）。
    /// </summary>
    private static UIElement? RenderPreset(UiNode node, Ctx ctx, string source, string path)
    {
        var name = Prop(node, "preset");
        if (!ctx.Reg.Presets.TryGetValue(name, out var spec))
            throw new InvalidOperationException($"{path}: 未知预设 '{name}'");
        var expanded = ExpandPreset(spec, node, out var why);
        if (expanded == null)
            throw new InvalidOperationException($"{path}: 预设 '{name}' 展开失败 —— {why}");
        return RenderNode(expanded, ctx, source, $"{path}▶{name}");
    }

    private static UiNode? ExpandPreset(UiRegistries.PresetSpec spec, UiNode node, out string? why)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in node.Props)
            if (kv.Key != "preset") args[kv.Key] = kv.Value;
        foreach (var k in args.Keys)
            if (!spec.Params.ContainsKey(k))
            {
                why = $"参数 '{k}' 不在预设声明里";
                return null;
            }
        why = null;
        return CloneWithArgs(spec.Skeleton, args, spec);
    }

    private static UiNode CloneWithArgs(UiNode n, Dictionary<string, string> args, UiRegistries.PresetSpec spec)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in n.Props)
        {
            var v = kv.Value;
            if (v.Length >= 2 && v[0] == '{' && v[^1] == '}')
            {
                var pname = v[1..^1];
                if (args.TryGetValue(pname, out var av)) { props[kv.Key] = av; continue; }
                if (spec.Params.ContainsKey(pname)) continue;   // 可选参数缺省 → 整个 prop 丢弃
            }
            props[kv.Key] = v;
        }
        var children = n.Children.Select(c => CloneWithArgs(c, args, spec)).ToList();
        return n with { Props = props, Children = children };
    }

    /// <summary>
    /// Text 的 color/size **回落值**（ADR-0022 §1/§2）：注册表默认（presets.v1.json 的 defaults 段）
    /// + style 语义样式类展开。数据为源 —— 渲染器不出现默认值字面量；给了 style 再给显式
    /// color/size 是校验期 ERROR，正常文档到不了"显式覆盖 style"的分支。
    /// 拆在 partial：UiRenderer 巨类冻结（只减不增），本 partial 是宿主侧的免费生长点。
    /// </summary>
    private static string TextColorFallback(UiNode node, Ctx ctx)
    {
        var fb = ctx.Reg.DefaultFor("Text", "color") ?? DefaultTextColor;
        if (Prop(node, "style") is { Length: > 0 } sn && ctx.Reg.Styles.TryGetValue(sn, out var m)
            && m.TryGetValue("color", out var sc)) fb = sc;
        return fb;
    }

    private static string? TextSizeFallback(UiNode node, Ctx ctx)
    {
        var fb = ctx.Reg.DefaultFor("Text", "size");
        if (Prop(node, "style") is { Length: > 0 } sn && ctx.Reg.Styles.TryGetValue(sn, out var m)
            && m.TryGetValue("size", out var ss)) fb = ss;
        return fb;
    }

    /// 宿主自绘节点（自绘批次，ADR-0017 §5）：视觉与状态机全在
    /// <see cref="Nodes.SignalLightBoardNode"/>，这里只做取值与分派。
    /// items 是**类型直通**绑定 —— 条件组是结构化对象，压成标量字段会丢信息。
    /// </summary>
    private static UIElement RenderSignalLightBoard(UiNode node, Ctx ctx, string here)
    {
        var lights = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.SignalLightItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<SignalLightItem> 的路径（数据源未提供或类型不符）");

        var vertical = false;
        if (Prop(node, "vertical") is { Length: > 0 } vv)
            vertical = vv[0] == '{' ? ctx.Resolve(vv[1..^1], out var bv) && string.Equals(bv?.ToString(), "true", StringComparison.Ordinal) : vv == "true";
        var spacing = 8d;
        if (Prop(node, "spacing") is { Length: > 0 } sp)
            spacing = sp[0] == '{' ? (ctx.Resolve(sp[1..^1], out var nv) ? Num(nv?.ToString() ?? "", 8) : 8) : Num(sp, 8);
        var align = Prop(node, "align") is { Length: > 0 } al ? al : "center";

        return Nodes.SignalLightBoardNode.Create(lights, vertical, spacing, align);
    }

    /// <summary>轮播图宿主节点（自绘批次）：取值与分派，视觉与播放状态机在 CarouselNode。</summary>
    private static UIElement RenderCarousel(UiNode node, Ctx ctx, string here)
    {
        var files = ResolveTyped<List<string>>(node, "files", ctx, here)
            ?? throw new InvalidOperationException($"{here}.files 必须是绑定到 List<string> 的路径");
        string Prop2(string name, string fb) =>
            Prop(node, name) is { Length: > 0 } v
                ? (v[0] == '{' ? (ctx.Resolve(v[1..^1], out var rv) ? rv?.ToString() ?? fb : fb) : v)
                : fb;
        var stretch = Prop2("stretch", "Uniform");
        var height = Num(Prop2("height", "160"), 160);
        var random = Prop2("random", "false") == "true";
        var interval = Num(Prop2("intervalSeconds", "5"), 5);
        var autoPlay = Prop2("autoPlay", "false") == "true";
        return Nodes.CarouselNode.Create(files, stretch, height, random, interval, autoPlay);
    }

    /// <summary>读一个**类型直通**绑定（宿主节点专用）：值不经字符串化，原对象交给节点。</summary>
    private static T? ResolveTyped<T>(UiNode node, string prop, Ctx ctx, string here) where T : class
    {
        var raw = Prop(node, prop);
        if (raw.Length < 2 || raw[0] != '{' || raw[^1] != '}') return null;
        return ctx.Resolve(raw[1..^1], out var v) && v is T t ? t : null;
    }

    /// <summary>比例条：track 走主题（资源引用），fill 走绑定解析后的色（语义名或用户色）。</summary>
    private static UIElement RenderRatioBar(UiNode node, Ctx ctx, string here)
    {
        double value = 0;
        ApplyValueSlot(node, "value", ctx, here, v => value = Math.Clamp(Num(v, 0), 0, 100));
        var height = 6d;
        ApplyValueSlot(node, "height", ctx, here, v => height = Num(v, 6));

        Brush fillBrush = System.Windows.Media.Brushes.Gray;   // 解析失败的兜底，与旧实现 (130,130,130) 同值（具名色）
        var semantic = Prop(node, "color");
        if (semantic.Length >= 2 && semantic[0] == '{' && semantic[^1] == '}')
        {
            var path = semantic[1..^1];
            void Eval()
            {
                if (!ctx.Resolve(path, out var v)) return;
                var s2 = v?.ToString() ?? "";
                if (ctx.Reg.IsToken("brush", s2))
                {
                    var k = ctx.Reg.ResourceKey("brush", s2)!;
                    if (System.Windows.Application.Current?.TryFindResource(k) is System.Windows.Media.Brush b2)
                        fillBrush = b2;   // 无 Application（测试宿主）或键缺失时保持默认灰
                }
                else
                {
                    try { if (new System.Windows.Media.BrushConverter().ConvertFromString(s2) is Brush b) fillBrush = b; } catch { }
                }
            }
            ctx.Rebinders.Add(Eval);
            Eval();
        }
        else if (ctx.Reg.IsToken("brush", semantic)
                 && System.Windows.Application.Current?.TryFindResource(ctx.Reg.ResourceKey("brush", semantic)! )
                     is System.Windows.Media.Brush b3)
        {
            fillBrush = b3;
        }

        var trackKey = ctx.Reg.ResourceKey("brush", "bg.input") ?? "BrushInputBG";
        return Nodes.RatioBarNode.Create(value, fillBrush, height, trackKey);
    }

    /// <summary>饼图宿主节点：slices 类型直通，角度与几何在节点里。</summary>
    private static UIElement RenderPieChart(UiNode node, Ctx ctx, string here)
    {
        var slices = ResolveTyped<System.Collections.Generic.IReadOnlyList<Nodes.PieSliceData>>(node, "slices", ctx, here)
            ?? throw new InvalidOperationException($"{here}.slices 必须是绑定到 List<PieSliceData> 的路径");
        var height = Prop(node, "height") is { Length: > 0 } h
            ? (h[0] == '{' ? (ctx.Resolve(h[1..^1], out var hv) ? Num(hv?.ToString() ?? "130", 130) : Num(h, 130)) : Num(h, 130))
            : 130;
        return Nodes.PieChartNode.Create(slices, height);
    }

    /// <summary>番茄钟表盘（P3 Sidecar 批次）：snapshot 类型直通，每秒随 Changed 重读快照。</summary>
    private static UIElement RenderPomodoroTimer(UiNode node, Ctx ctx, string here)
    {
        var snap = ResolveTyped<SideDesk.Services.Modules.PomodoroSnapshot>(node, "snapshot", ctx, here)
            ?? throw new InvalidOperationException(
                $"{here}.snapshot 必须是绑定到 PomodoroSnapshot 的路径（数据源未提供或类型不符）");
        var view = Nodes.PomodoroTimerNode.Create(snap);
        ctx.Rebinders.Add(() => view.Update(snap));
        return view;
    }

    /// <summary>便签列表宿主节点：notes 类型直通（便签原对象），行视觉与 hover 在节点里，每行交互归宿主。</summary>
    private static UIElement RenderStickyBoard(UiNode node, Ctx ctx, string here)
    {
        var notes = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.StickyNote>>(node, "notes", ctx, here)
            ?? throw new InvalidOperationException($"{here}.notes 必须是绑定到 List<StickyNote> 的路径（数据源未提供或类型不符）");

        var editMode = false;
        if (Prop(node, "editMode") is { Length: > 0 } em)
            editMode = em[0] == '{'
                ? ctx.Resolve(em[1..^1], out var ev) && string.Equals(ev?.ToString(), "true", StringComparison.Ordinal)
                : em == "true";

        return Nodes.StickyBoardNode.Create(notes, editMode);
    }

    /// <summary>记事列表宿主节点：与 RenderStickyBoard 同构。</summary>
    private static UIElement RenderDeskNoteBoard(UiNode node, Ctx ctx, string here)
    {
        var notes = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.DeskNote>>(node, "notes", ctx, here)
            ?? throw new InvalidOperationException($"{here}.notes 必须是绑定到 List<DeskNote> 的路径（数据源未提供或类型不符）");

        var editMode = false;
        if (Prop(node, "editMode") is { Length: > 0 } em)
            editMode = em[0] == '{'
                ? ctx.Resolve(em[1..^1], out var ev) && string.Equals(ev?.ToString(), "true", StringComparison.Ordinal)
                : em == "true";

        return Nodes.DeskNoteBoardNode.Create(notes, editMode);
    }

    /// <summary>待办列表宿主节点：items 类型直通（待办原对象），行视觉与行内状态在节点里，每行交互归宿主。</summary>
    private static UIElement RenderTodoBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.TodoItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<TodoItem> 的路径（数据源未提供或类型不符）");

        return Nodes.TodoBoardNode.Create(items);
    }

    /// <summary>内嵌网页宿主节点：url 走绑定（文本槽位规则下 URL 的唯一合规形态），初始化与释放自包含。</summary>
    private static UIElement RenderWebView(UiNode node, Ctx ctx, string here)
    {
        var raw = Prop(node, "url");
        string url;
        if (raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}')
        {
            url = ctx.Resolve(raw[1..^1], out var v) ? v?.ToString() ?? "" : "";
            if (url.Length == 0) Log($"{here}.url 绑定 '{raw}' 取不到（数据源未提供或值为空）—— 卡片将留白板");
        }
        else
        {
            url = raw;   // 字面量（注册表把该槽位声明为 textToken，正常文档到不了这里）
        }
        return Nodes.WebViewNode.Create(url);
    }

    /// <summary>剪贴板收藏宿主节点：items 类型直通（收藏原对象）+ editMode（决定删除钮是否出现），
    /// 行视觉与 hover 显隐在节点里，复制/粘贴/删除/右键菜单归宿主。</summary>
    private static UIElement RenderClipboardBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.ClipboardSavedItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<ClipboardSavedItem> 的路径（数据源未提供或类型不符）");

        var editMode = false;
        if (Prop(node, "editMode") is { Length: > 0 } em)
            editMode = em[0] == '{'
                ? ctx.Resolve(em[1..^1], out var ev) && string.Equals(ev?.ToString(), "true", StringComparison.Ordinal)
                : em == "true";

        return Nodes.ClipboardBoardNode.Create(items, editMode);
    }

    /// <summary>剪贴板历史宿主节点：items 类型直通（全局历史的当前快照），行视觉在节点里，
    /// 列表变化由宿主订阅服务事件后调节点的原地重建（不走整卡重绘）。</summary>
    private static UIElement RenderClipboardHistoryBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Services.ClipboardEntry>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到剪贴板历史的路径（数据源未提供或类型不符）");

        var view = Nodes.ClipboardHistoryNode.Create();
        if (view is FrameworkElement el && el.Tag is Nodes.ClipboardHistoryNode board)
            board.Rebuild(items);
        return view;
    }

    /// <summary>打卡按钮网格宿主节点：items 类型直通 + 列数 + 样式；按钮视觉在节点里，
    /// 打卡/编辑/删除与两个设置菜单归宿主。</summary>
    private static UIElement RenderCheckInBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.CheckInItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<CheckInItem> 的路径（数据源未提供或类型不符）");

        var columns = 1;
        if (Prop(node, "columnCount") is { Length: > 0 } c)
        {
            var raw = c[0] == '{'
                ? (ctx.Resolve(c[1..^1], out var cv) ? cv?.ToString() ?? "1" : "1")
                : c;
            columns = (int)Num(raw, 1);
        }

        var style = "IconTextVertical";
        if (Prop(node, "buttonStyle") is { Length: > 0 } s)
            style = s[0] == '{'
                ? (ctx.Resolve(s[1..^1], out var sv) ? sv?.ToString() ?? style : style)
                : s;

        return Nodes.CheckInBoardNode.Create(items, columns, style);
    }

    /// <summary>数字员工网格宿主节点：items 类型直通（员工原对象）+ 列数；卡片视觉与状态提示在节点里，
    /// 悬停拉后端状态、点击打开网页与三个菜单归宿主。</summary>
    private static UIElement RenderEmployeeBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.DigitalEmployee>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到员工列表的路径（数据源未提供或类型不符）");

        var columns = 3;
        if (Prop(node, "columnCount") is { Length: > 0 } c)
        {
            var raw = c[0] == '{'
                ? (ctx.Resolve(c[1..^1], out var cv) ? cv?.ToString() ?? "3" : "3")
                : c;
            columns = (int)Num(raw, 3);
        }

        return Nodes.EmployeeBoardNode.Create(items, columns);
    }

    /// <summary>插件宿主节点：把插件 id 交给节点取 UI（取不到时节点自己画弱化提示），宿主不参与。</summary>
    private static UIElement RenderPluginHost(UiNode node, Ctx ctx, string here)
    {
        var raw = Prop(node, "pluginId");
        var pluginId = raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}'
            ? (ctx.Resolve(raw[1..^1], out var v) ? v?.ToString() ?? "" : "")
            : raw;
        return Nodes.PluginHostNode.Create(pluginId);
    }

    /// <summary>好友列表宿主节点：items 类型直通（好友原对象），行视觉与空态占位在节点里；
    /// 头像异步回填、占位点击与列表解析归宿主。</summary>
    private static UIElement RenderFriendBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Services.FriendUser>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到好友列表的路径（数据源未提供或类型不符）");

        return Nodes.FriendBoardNode.Create(items);
    }

    /// <summary>计时器卡片宿主节点：items 类型直通 + editMode（决定编辑字形是否可见）；卡片视觉在节点里，
    /// 每秒刷新、开关计时的落库与右键菜单归宿主。</summary>
    private static UIElement RenderTimerBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.TimerItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<TimerItem> 的路径（数据源未提供或类型不符）");

        var editMode = false;
        if (Prop(node, "editMode") is { Length: > 0 } em)
            editMode = em[0] == '{'
                ? ctx.Resolve(em[1..^1], out var ev) && string.Equals(ev?.ToString(), "true", StringComparison.Ordinal)
                : em == "true";

        return Nodes.TimerBoardNode.Create(items, editMode);
    }

    /// <summary>倒计时卡片宿主节点：items 类型直通 + editMode（决定编辑字形是否可见）；卡片视觉在节点里，
    /// 每秒 tick、到期提醒（闪烁/弹窗/休眠/关机）与右键菜单归宿主。</summary>
    private static UIElement RenderCountdownBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.CountdownItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<CountdownItem> 的路径（数据源未提供或类型不符）");

        var editMode = false;
        if (Prop(node, "editMode") is { Length: > 0 } em)
            editMode = em[0] == '{'
                ? ctx.Resolve(em[1..^1], out var ev) && string.Equals(ev?.ToString(), "true", StringComparison.Ordinal)
                : em == "true";

        return Nodes.CountdownBoardNode.Create(items, editMode);
    }

    /// <summary>文件区卡片宿主节点：items 类型直通 + layout / columnCount / editMode 三个结构性参数；
    /// 项视觉与拖拽区在节点里，拖拽事件、右键菜单与点击打开（两种布局语义不同）归宿主。</summary>
    /// <summary>List（#238）：纵向列表容器 + 构建期空态（itemCount 绑到 0 且有 emptyText）。</summary>

    private static UIElement RenderList(UiNode node, Ctx ctx, string source, string here)

    {

        var panel = new StackPanel();

        var spacing = Num(StructuralProp(node, "spacing", here), 6);

        var count = -1d;

        ApplyValueSlot(node, "itemCount", ctx, here, v => count = Num(v, -1));

        if (count == 0 && Prop(node, "emptyText").Length > 0)

        {

            var tip = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(4) };

            ApplyValueSlot(node, "emptyText", ctx, here, v => tip.Text = v);

            UiTokens.SetBrush(tip, TextBlock.ForegroundProperty, "text.muted");

            panel.Children.Add(tip);

        }

        var kids = RenderChildren(node, ctx, source, here);

        for (var i = 0; i < kids.Count; i++)

        {

            ApplyGap(kids[i], spacing, last: i == kids.Count - 1, horizontal: false);

            panel.Children.Add(kids[i]);

        }

        ApplyCommon(panel, node, ctx, here);

        return panel;

    }



    /// <summary>Badge（#238）：圆角药丸 + 文本。</summary>

    private static UIElement RenderBadge(UiNode node, Ctx ctx, string here)

    {

        var border = new Border

        {

            CornerRadius = Services.ThemeTokens.Radius(4),   // 有 radius 槽位时按 token 覆盖

            Padding = new Thickness(6, 2, 6, 2)

        };

        ApplyRadius(node, "radius", ctx, border);

        ApplyBrush(node, "color", ctx, border, Border.BackgroundProperty, DefaultAccentColor);



        var tb = new TextBlock { FontSize = UiTokens.Font("tiny") };

        ApplyTextProps(node, ctx, here, tb, t => tb.Text = t);

        ApplyBrush(node, "fg", ctx, tb, TextBlock.ForegroundProperty, null);

        border.Child = tb;



        ApplyCommon(border, node, ctx, here);

        return border;

    }



    /// <summary>CalendarGrid（#238）：7 列日期格；firstDay 偏移、marked 高亮、title 可选。</summary>

    private static UIElement RenderCalendarGrid(UiNode node, Ctx ctx, string here)

    {

        var root = new StackPanel();

        var title = Prop(node, "title");

        if (title.Length > 0)

        {

            var head = new TextBlock { FontSize = UiTokens.Font("small"), Margin = new Thickness(0, 0, 0, 4) };

            ApplyValueSlot(node, "title", ctx, here, v => head.Text = v);

            UiTokens.SetBrush(head, TextBlock.ForegroundProperty, "text.main");

            root.Children.Add(head);

        }



        string days = "", marked = "";

        ApplyValueSlot(node, "days", ctx, here, v => days = v);

        ApplyValueSlot(node, "marked", ctx, here, v => marked = v);

        var firstDay = 0;

        ApplyValueSlot(node, "firstDay", ctx, here, v => firstDay = (int)Num(v, 0));



        var cell = Num(StructuralProp(node, "cellSize", here), 22);

        var markedSet = new HashSet<string>(marked.Split(',', StringSplitOptions.RemoveEmptyEntries));

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7 };

        for (var i = 0; i < firstDay; i++)

            grid.Children.Add(new Border { Width = cell, Height = cell });   // 月初空位

        foreach (var d in days.Split(',', StringSplitOptions.RemoveEmptyEntries))

        {

            var box = new Border

            {

                Width = cell,

                Height = cell,

                CornerRadius = Services.ThemeTokens.Radius(4),

                Child = new TextBlock

                {

                    Text = d.Trim(),

                    FontSize = UiTokens.Font("tiny"),

                    HorizontalAlignment = HorizontalAlignment.Center,

                    VerticalAlignment = VerticalAlignment.Center

                }

            };

            var text = (TextBlock)box.Child;

            if (markedSet.Contains(d.Trim()))

            {

                UiTokens.SetBrush(box, Border.BackgroundProperty, "accent");

                UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.onAccent");

            }

            else

            {

                UiTokens.SetBrush(text, TextBlock.ForegroundProperty, "text.main");

            }

            grid.Children.Add(box);

        }

        root.Children.Add(grid);



        ApplyCommon(root, node, ctx, here);

        return root;

    }



    /// <summary>FileDrop（#238）：拖放区；声明 drop 事件后接拖入，路径写进 Tag 并调动作。</summary>

    private static UIElement RenderFileDrop(UiNode node, Ctx ctx, string here)

    {

        var height = Num(StructuralProp(node, "height", here), 64);

        var hintText = new TextBlock { FontSize = UiTokens.Font("small") };

        ApplyValueSlot(node, "hint", ctx, here, v => hintText.Text = v);

        UiTokens.SetBrush(hintText, TextBlock.ForegroundProperty, "text.muted");



        var box = new Border

        {

            Height = height,

            CornerRadius = Services.ThemeTokens.Radius(4),

            BorderThickness = new Thickness(1),

            Child = hintText

        };

        ApplyRadius(node, "radius", ctx, box);

        ApplyBrush(node, "color", ctx, box, Border.BackgroundProperty, null);

        ApplyBrush(node, "border", ctx, box, Border.BorderBrushProperty, null);

        ApplyCommon(box, node, ctx, here);



        if (node.Events.TryGetValue("drop", out var action))

        {

            box.AllowDrop = true;

            box.DragOver += (_, e) => e.Effects = DragDropEffects.Copy;

            box.Drop += (_, e) =>

            {

                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

                var paths = (string[])e.Data.GetData(DataFormats.FileDrop)!;

                box.Tag = paths;   // 动作名不携带参数（ADR-0017 §1）：落下结果经 Tag 交给宿主

                if (ctx.Actions == null || !ctx.Actions.TryInvoke(action))

                    Log($"{here} 的动作 '{action}' 未注册（宿主未提供或名字拼错）");

            };

        }

        return box;

    }



    private static UIElement RenderFileAreaBoard(UiNode node, Ctx ctx, string here)
    {
        var items = ResolveTyped<System.Collections.Generic.IReadOnlyList<SideDesk.Models.FileAreaItem>>(node, "items", ctx, here)
            ?? throw new InvalidOperationException($"{here}.items 必须是绑定到 List<FileAreaItem> 的路径（数据源未提供或类型不符）");

        var layout = "List";
        if (Prop(node, "layout") is { Length: > 0 } l)
            layout = l[0] == '{'
                ? (ctx.Resolve(l[1..^1], out var lv) ? lv?.ToString() ?? layout : layout)
                : l;

        var columnCount = 1;
        if (Prop(node, "columnCount") is { Length: > 0 } c)
        {
            var raw = c[0] == '{'
                ? (ctx.Resolve(c[1..^1], out var cv) ? cv?.ToString() ?? "1" : "1")
                : c;
            columnCount = (int)Num(raw, 1);
        }

        var editMode = false;
        if (Prop(node, "editMode") is { Length: > 0 } em)
            editMode = em[0] == '{'
                ? ctx.Resolve(em[1..^1], out var ev) && string.Equals(ev?.ToString(), "true", StringComparison.Ordinal)
                : em == "true";

        var panelTitle = Prop(node, "panelTitle") is { Length: > 0 } pt
            ? (pt[0] == '{' ? (ctx.Resolve(pt[1..^1], out var pv) ? pv?.ToString() : null) : pt)
            : null;

        return Nodes.FileAreaBoardNode.Create(items, layout, columnCount, editMode, panelTitle);
    }
}
