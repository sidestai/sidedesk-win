using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 卡片行「长按拖拽调序」的接线层（#845）：把 <see cref="RowDragSort"/>（只管交互与落点）接到卡片的
/// 两种顺序口径上，卡片构建处一行调用即可。
///
/// <para><b>行元素取自容器 Children</b>：宿主自绘节点（StickyBoardNode / TimerBoardNode / …）的既有契约
/// 就是「第 i 个孩子 ↔ 第 i 条数据」，宿主 Wire 行行为也按同一位置对应，故这里直接按位置配对，
/// 不必让每张卡片再把行元素数组传一遍。配对每次事件重做：有的节点（信号灯）会就地重建孩子。</para>
///
/// <para><b>两种口径</b>：显示序是<b>派生</b>的卡片（便签/记事按更新时间倒序、剪贴板收藏按收藏时间倒序、
/// 待办未完成在前、文件区按加入时间倒序）用 <see cref="AttachDerived{T}"/> —— 只改列表顺序会被派生规则
/// 洗回去，须写 <c>SortIndex</c> 让手工序接管（判据见 <see cref="ManualOrder"/>）；显示序就是列表序的
/// 卡片（计时器/倒计时/打卡/数据看板）用 <see cref="AttachList{T}"/> —— 就地移动即生效，
/// 且行级存储按位置落 <c>local_item_row.sort_order</c>。</para>
///
/// <para><b>落盘与重绘</b>经 <see cref="PanelCardContext"/>（<c>ConfigManager.Save()</c> + 宿主注入的
/// <c>Refresh</c>），本类不碰宿主私有状态。</para>
/// </summary>
internal static class CardRowSort
{
    /// <summary>
    /// 派生序卡片：按落点重排<b>显示序</b>，再把 1..n 写回各项的 <c>SortIndex</c>（同一批模型对象，
    /// 故不必改动承载列表的顺序）—— 手工序自此接管，从未拖过的存量数据显示序零变化。
    /// </summary>
    /// <param name="ordered">当前显示序（宿主与节点共用的那一份排序结果）。</param>
    /// <param name="vertical">false = 横向或网格布局（落点按列中线判）。</param>
    public static void AttachDerived<T>(PanelCardContext ctx, UIElement? board, IReadOnlyList<T> ordered,
                                        Action<T, int> setIndex, bool vertical = true)
    {
        if (board is not Panel container || ordered.Count < 2) return;
        RowDragSort.Attach(container, new RowDragSort.Options
        {
            Rows = () => Project(container, ordered),
            VerticalFlow = () => vertical,
            Commit = drop =>
            {
                if (drop.Payload.Data is not T moved) return;
                var display = new List<T>(ordered);
                var from = display.IndexOf(moved);
                if (from < 0) return;
                RowDragSort.Move(display, from, drop.InsertIndex);
                ManualOrder.Reindex(display, setIndex);
                Done(ctx);
            }
        });
    }

    /// <summary>
    /// 列表序卡片：就地移动到落点（承载列表本身就是显示序，行级存储按位置落 sort_order）。
    /// <paramref name="afterMove"/> 给「顺序还镜像在模型字段里」的卡片用（如打卡的 <c>SortIndex</c>，
    /// 加载时按它排 —— 不重排就会被洗回原序）。
    /// </summary>
    public static void AttachList<T>(PanelCardContext ctx, UIElement? board, List<T> items, bool vertical = true,
                                     Action? afterMove = null)
    {
        if (board is not Panel container || items.Count < 2) return;
        RowDragSort.Attach(container, new RowDragSort.Options
        {
            Rows = () => Project(container, items),
            VerticalFlow = () => vertical,
            Commit = drop =>
            {
                if (drop.Payload.Data is not T moved) return;
                var from = items.IndexOf(moved);
                if (from < 0) return;
                RowDragSort.Move(items, from, drop.InsertIndex);
                afterMove?.Invoke();
                Done(ctx);
            }
        });
    }

    /// <summary>
    /// 文件区（派生序：加入时间倒序）——列表与浮层两种布局各挂一处，同一时刻只有一处存在，
    /// 另一处容器为 null 自然不挂。收进接线层是为了不让冻结巨类 <c>NativeModePanel.FileAreaCard.cs</c> 长行。
    /// </summary>
    public static void AttachFileArea(PanelCardContext ctx, FileAreaBoardNode board)
    {
        AttachDerived(ctx, board.ListContainer, board.Rows.Select(r => r.Item).ToList(),
            (f, i) => f.SortIndex = i, vertical: board.ListContainer is StackPanel);
        AttachDerived(ctx, board.PopupStack, board.PopupRows.Select(r => r.Item).ToList(),
            (f, i) => f.SortIndex = i);
    }

    /// <summary>
    /// 分组内子卡片（#845）：渲染子面板 + 挂长按拖拽调序。渲染要用宿主的私有构造/包装方法
    /// （<c>CreatePanelWidget</c> / <c>WrapResizable</c>），故以委托注入，逻辑本体收在接线层——
    /// 既不回填冻结巨类 <c>NativeModePanel</c>（红线 8），也让「子面板填充」与「调序接线」聚在一处。
    ///
    /// <para><b>抓取源限定标题栏手柄</b>：子卡片自身可能还带行拖拽（便签/待办/计时…挂在卡片内容区），
    /// 外层分组若在子卡片任意位置都能抓，就会与内层抢同一次长按。故外层只在 <paramref name="grabSource"/>
    /// 判定为「标题栏手柄」时抓取（与顶层卡片「拖标题栏调序」同口径），内外层各管一块命中区。</para>
    ///
    /// <para><b>落点回填</b>：置顶子面板被提取到置顶区、不在内容容器里，故按「已渲染槽位」回填新序
    /// （置顶项原位不动），再落盘整卡重绘。</para>
    /// </summary>
    public static void AttachGroupChildren(PanelItem group, Panel contentPanel,
        Func<PanelItem, UIElement?> createWidget, Func<FrameworkElement, PanelItem, UIElement> wrapResizable,
        Action saveRefresh, Func<object?, bool> grabSource)
    {
        var rendered = new List<PanelItem>();
        var slots = new List<int>();
        var rowEls = new List<UIElement>();
        var children = group.ChildPanels;
        if (children == null) return;
        for (var ci = 0; ci < children.Count; ci++)
        {
            var child = children[ci];
            if (child.IsPinned) continue;                 // 置顶子面板由置顶区渲染，不在内容容器里
            var widget = createWidget(child);
            if (widget == null) continue;
            // 与顶层渲染一致：未走 WrapWidget 的自定义卡片也附加可调高能力（否则编辑模式无底部手柄）
            if (widget is FrameworkElement cwfe && cwfe.Uid != "wrapHandled")
                widget = wrapResizable(cwfe, child);
            contentPanel.Children.Add(widget);
            rendered.Add(child);
            slots.Add(ci);
            rowEls.Add(widget);
        }

        RowDragSort.Attach(contentPanel, new RowDragSort.Options
        {
            Rows = () =>
            {
                var rows = new List<RowDragSort.Row>(rowEls.Count);
                for (var i = 0; i < rowEls.Count && i < rendered.Count; i++)
                    rows.Add(new RowDragSort.Row(rowEls[i], rendered[i]));
                return rows;
            },
            VerticalFlow = () => true,
            GrabSource = grabSource,
            Commit = drop =>
            {
                if (drop.Payload.Data is not PanelItem moved) return;
                var from = rendered.IndexOf(moved);
                if (from < 0) return;
                var newOrder = new List<PanelItem>(rendered);
                RowDragSort.Move(newOrder, from, drop.InsertIndex);
                for (var k = 0; k < slots.Count && k < newOrder.Count; k++)
                    children[slots[k]] = newOrder[k];
                saveRefresh();
            }
        });
    }

    /// <summary>
    /// 取声明式卡片里「真正装各行单元格」的容器。<c>Repeat</c> 会把各项包进它自己的列容器
    /// （StackPanel / UniformGrid，见 <c>UiRenderer.Repeat</c>），故 body 根的孩子才是单元格容器——
    /// 返回根下第一个 <see cref="Panel"/> 孩子；根本身就是单元格容器（无 Repeat 包裹）时回落返回根。
    /// </summary>
    public static Panel? CellsContainer(UIElement? body)
    {
        if (body is not Panel root) return null;
        foreach (var ch in root.Children)
            if (ch is Panel p) return p;
        return root;
    }

    /// <summary>按位置配对容器孩子与数据（多出的一边自然缺席：空态提示等附属元素不参与调序）。</summary>
    private static List<RowDragSort.Row> Project<T>(Panel container, IReadOnlyList<T> data)
    {
        var rows = new List<RowDragSort.Row>(Math.Min(container.Children.Count, data.Count));
        for (var i = 0; i < container.Children.Count && i < data.Count; i++)
            rows.Add(new RowDragSort.Row(container.Children[i], data[i]!));
        return rows;
    }

    /// <summary>顺序改完：落盘 + 交还宿主整卡重绘（与卡片内既有的删除/勾选同一口径）。</summary>
    private static void Done(PanelCardContext ctx)
    {
        ctx.ConfigManager?.Save();
        ctx.Refresh?.Invoke();
    }
}
