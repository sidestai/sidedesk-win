using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using SideDesk.Framework;

namespace SideDesk.Controls;

/// <summary>
/// 行项「长按拖拽调序」共用基元（#840/#845）：把「长按抓起一行 → 拖动时撑开落点缺口 → 松手按落点插入」
/// 收敛成一处，各卡片的行容器挂一次即可（<see cref="Attach"/>）。本基元**只负责交互与落点计算**，
/// 不改数据：顺序落库、云同步、重绘全在调用方的 <see cref="Options.Commit"/> 里。
///
/// <para><b>为什么不复用卡片级拖拽</b>：卡片级（<c>NativeModePanel.Drag.cs</c>）的落点判据是
/// <c>dynamicContent</c> 的一维堆叠，指示条是 XAML 里的常驻覆盖元素。行容器有网格（多列 UniformGrid）、
/// 弹层（Popup 内是独立可视树）等形态，没有可挂常驻指示条的父级。因此这里改用
/// <b>「撑开落点行的 Margin」</b>作插入指示：不新增可视元素、不改容器 Children（拖拽中改 Children 会重排，
/// 命中判据随之自反馈抖动），对任意容器形态都成立。</para>
///
/// <para><b>命中判据取快照</b>：行矩形在「抓起时」与「首次拖过某容器时」各量一次，之后只在行数变化时重量 ——
/// 指示缺口本身就改 Margin，若每次 DragOver 都重新量取，落点会在行边界上来回跳。</para>
///
/// <para><b>不要求编辑模式</b>：与卡片级拖拽同口径（#93），长按即抓取。等待期内松手 = 普通点击照常，
/// 等待期内移动超系统阈值 = 判为划动取消（见 <see cref="LongPressDrag"/>）。文本框上的长按不抓取
/// （否则选字与光标定位会被拖拽吃掉）。</para>
/// </summary>
internal static class RowDragSort
{
    /// <summary>拖拽数据格式（与既有 <c>PanelItemId</c> / <c>QuickGroupId</c> / 文件拖入等格式互不相干）。</summary>
    public const string Format = "SideDesk/RowSort";

    /// <summary>落点缺口厚度（px）：撑开目标行的前缘或后缘外边距，让「插到哪」看得见。</summary>
    internal const double GapPx = 6;

    /// <summary>被拖行的淡化不透明度（与卡片级拖拽、快捷项拖拽同一观感值）。</summary>
    private const double DragOpacity = 0.65;

    /// <summary>拖拽载荷：<see cref="Data"/> 的形状由调用方定义（行模型对象或其身份），
    /// <see cref="From"/> 是它在<b>源容器</b>里的行索引。</summary>
    public sealed record Payload(string Family, object Data, FrameworkElement Source, int From);

    /// <summary>一次落点：载荷 + 目标插入位（<b>目标容器</b>的行索引空间，0..行数；行数 = 插到末尾）。</summary>
    public sealed record Drop(Payload Payload, int InsertIndex);

    /// <summary>一行：<see cref="Element"/> 是可视元素（量矩形、撑缺口用），<see cref="Data"/> 是它对应的载荷数据。
    /// 两者一次投影出来，杜绝「行序」与「数据序」各算一遍而对不上的可能。</summary>
    public sealed record Row(UIElement Element, object Data);

    /// <summary>挂载参数。</summary>
    public sealed class Options
    {
        /// <summary>当前各行（顺序 = 数据顺序）。每次事件都重新取：整卡重绘会换掉元素实例。</summary>
        public required Func<IReadOnlyList<Row>> Rows { get; init; }

        /// <summary>落点提交：改数据顺序 + 落盘 + 重绘都由调用方做。</summary>
        public required Action<Drop> Commit { get; init; }

        /// <summary>同族标识：非空时接受同族<b>其他容器</b>拖来的行（如快捷组跨组移动）；空 = 只接受本容器的。</summary>
        public string Family { get; init; } = "";

        /// <summary>行流方向：true = 竖向堆叠（落点按行中线上下判）；false = 横向或网格（按列中线左右判）。
        /// 用委托而非定值：快捷组的列数可在运行时经分组菜单改（见 QuickGroupPanelBuilder）。</summary>
        public Func<bool> VerticalFlow { get; init; } = () => true;

        /// <summary>附加资格判定（返回 false = 本次按压不抓取）。</summary>
        public Func<bool>? Enabled { get; init; }
    }

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "RowDragSortState", typeof(State), typeof(RowDragSort), new PropertyMetadata(null));

    /// <summary>当前处于「撑开缺口」态的容器：拖拽结束（松手/Esc/拖出窗口）时统一收回 ——
    /// 跨容器拖拽时目标容器不会走自己的 Drop，只靠各自清理会留下撑开的行。</summary>
    private static readonly List<State> Gapped = new();

    /// <summary>
    /// 给一个行容器挂上长按拖拽调序（幂等：重复挂载只换参数，不重复订阅事件）。
    /// </summary>
    public static void Attach(FrameworkElement container, Options options)
    {
        if (container.GetValue(StateProperty) is State existing) { existing.Opts = options; return; }
        var st = new State(container, options);
        container.SetValue(StateProperty, st);
        container.AllowDrop = true;
        LongPressDrag.Attach(container, info => StartDrag(st, info), info => CanGrab(st, info));
        container.DragOver += (_, e) => OnDragOver(st, e);
        container.Drop += (_, e) => OnDrop(st, e);
    }

    /// <summary>
    /// 由「鼠标在容器内的位置」算落点行索引（0..rows.Count，语义 = 插到该行之前；Count = 插到末尾）。
    /// 纯函数，可单测。
    ///
    /// <para>竖向流：以各行<b>中线</b>为界（与卡片级 <c>GetPanelDrop</c> 同判据）。
    /// 横向/网格流：先按 Y 定位视觉行（落在更上面的行之前 = 插到该行行首，等价于上一行行尾），
    /// 同一视觉行内再按 X 中线取前/后。</para>
    /// </summary>
    internal static int InsertIndexAt(IReadOnlyList<Rect> rows, Point pos, bool verticalFlow)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (verticalFlow)
            {
                if (pos.Y < r.Y + r.Height / 2) return i;
                continue;
            }
            if (pos.Y < r.Y) return i;
            if (pos.Y <= r.Y + r.Height && pos.X < r.X + r.Width / 2) return i;
        }
        return rows.Count;
    }

    /// <summary>
    /// 就地移动一行：<paramref name="insertBefore"/> 是<b>移动前</b>列表里的落点索引（0..Count，Count = 移到末尾）。
    /// 落在自己原位（<c>from</c> 或 <c>from+1</c>）时不动 —— 与 <see cref="OnDrop"/> 的无变化短路同一口径。
    /// </summary>
    public static void Move<T>(IList<T> list, int from, int insertBefore)
    {
        if (list == null || from < 0 || from >= list.Count) return;
        var to = Math.Clamp(insertBefore, 0, list.Count);
        if (to == from || to == from + 1) return;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to > from ? to - 1 : to, item);
    }

    // ===== 交互流程 =====

    private static bool CanGrab(State st, LongPressDrag.PressInfo info)
    {
        if (st.Opts.Enabled?.Invoke() == false) return false;
        // 文本框内长按 = 选字/定位光标，不抓取（TextBox 亦派生自 TextBoxBase）
        if (info.OriginalSource is TextBoxBase) return false;
        var rows = st.Opts.Rows();
        if (rows.Count < 2) return false;                                   // 只有一项：无从调序
        return RowIndexAt(rows, st.Container, info.Position) >= 0;          // 按在行间空白/非行元素上不抓取
    }

    private static void StartDrag(State st, LongPressDrag.PressInfo info)
    {
        if (!CanGrab(st, info)) return;
        var rows = st.Opts.Rows();
        var from = RowIndexAt(rows, st.Container, info.Position);
        if (from < 0) return;
        st.Snapshot(rows);
        var grabbed = rows[from].Element as FrameworkElement;
        if (grabbed != null) grabbed.Opacity = DragOpacity;
        try
        {
            var payload = new Payload(st.Opts.Family, rows[from].Data, st.Container, from);
            DragDrop.DoDragDrop(st.Container, new DataObject(Format, payload), DragDropEffects.Move);
        }
        finally
        {
            if (grabbed != null) grabbed.Opacity = 1;
            ClearAllGaps();
            st.InsertIndex = -1;
        }
    }

    private static void OnDragOver(State st, DragEventArgs e)
    {
        if (e.Data.GetData(Format) is not Payload p || !Accepts(st, p)) return;   // 非本族行拖拽：放行给文件拖入等既有处理器
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        var rows = st.Opts.Rows();
        st.EnsureSnapshot(rows);
        ApplyGap(st, rows, InsertIndexAt(st.Rects, e.GetPosition(st.Container), st.Opts.VerticalFlow()));
    }

    private static void OnDrop(State st, DragEventArgs e)
    {
        if (e.Data.GetData(Format) is not Payload p || !Accepts(st, p)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.Move;
        var rows = st.Opts.Rows();
        st.EnsureSnapshot(rows);
        var idx = st.InsertIndex >= 0
            ? st.InsertIndex
            : InsertIndexAt(st.Rects, e.GetPosition(st.Container), st.Opts.VerticalFlow());
        ClearGap(st);
        st.InsertIndex = -1;
        // 原地落下（插到自己前/后）＝顺序未变：不提交，省掉一次全卡重绘与云推送
        if (ReferenceEquals(p.Source, st.Container) && (idx == p.From || idx == p.From + 1)) return;
        var commit = st.Opts.Commit;
        var drop = new Drop(p, idx);
        // 延后到 DoDragDrop 卸载之后再改数据 + 整卡重绘：行拖拽的落点容器就是拖拽源本身
        // （DoDragDrop(st.Container, …)）。此刻若同步提交，RenderPanels 会在 OLE 拖拽循环内重建
        // 并销毁 st.Container，OLE 的光标清理随之错乱——松手后鼠标停在「禁用」态不恢复。
        UiDispatch.Post(() => commit(drop), DispatcherPriority.Background);
    }

    private static bool Accepts(State st, Payload p) =>
        ReferenceEquals(p.Source, st.Container)
        || (st.Opts.Family.Length > 0 && p.Family == st.Opts.Family);

    /// <summary>按下点命中第几行（-1 = 没按在行上）。用实时矩形：此刻还没有缺口，量到的就是所见布局。</summary>
    private static int RowIndexAt(IReadOnlyList<Row> rows, FrameworkElement container, Point pos)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Element is not FrameworkElement fe) continue;
            var top = fe.TranslatePoint(new Point(0, 0), container);
            if (new Rect(top, new Size(fe.ActualWidth, fe.ActualHeight)).Contains(pos)) return i;
        }
        return -1;
    }

    // ===== 落点指示：撑开目标行的前缘/后缘外边距 =====

    private static void ApplyGap(State st, IReadOnlyList<Row> rows, int idx)
    {
        if (idx == st.InsertIndex) return;      // 缺口没换位置：不动（也避免反复触发布局）
        ClearGap(st);
        st.InsertIndex = idx;
        var row = GapRow(rows, idx, out var leading);
        if (row == null) return;
        st.GapRow = row;
        st.GapOriginal = row.Margin;
        var m = row.Margin;
        if (st.Opts.VerticalFlow()) { if (leading) m.Top += GapPx; else m.Bottom += GapPx; }
        else { if (leading) m.Left += GapPx; else m.Right += GapPx; }
        row.Margin = m;
        Gapped.Add(st);
    }

    /// <summary>缺口挂在哪一行：插到第 idx 行之前 = 撑开它的前缘；插到末尾 = 撑开最后一行的后缘。</summary>
    private static FrameworkElement? GapRow(IReadOnlyList<Row> rows, int idx, out bool leading)
    {
        leading = idx < rows.Count;
        if (rows.Count == 0) return null;
        return (leading ? rows[idx] : rows[^1]).Element as FrameworkElement;
    }

    private static void ClearGap(State st)
    {
        if (st.GapRow == null) return;
        st.GapRow.Margin = st.GapOriginal;
        st.GapRow = null;
        Gapped.Remove(st);
    }

    private static void ClearAllGaps()
    {
        for (var i = Gapped.Count - 1; i >= 0; i--) ClearGap(Gapped[i]);
        Gapped.Clear();
    }

    /// <summary>一个容器的挂载态（经附加属性挂在容器上，随元素一起被回收）。</summary>
    private sealed class State(FrameworkElement container, Options opts)
    {
        public FrameworkElement Container { get; } = container;
        public Options Opts { get; set; } = opts;
        public List<Rect> Rects { get; } = new();
        public int InsertIndex { get; set; } = -1;
        public FrameworkElement? GapRow { get; set; }
        public Thickness GapOriginal { get; set; }

        /// <summary>量取各行在容器坐标系里的矩形（与 <see cref="Options.Rows"/> 同序）。</summary>
        public void Snapshot(IReadOnlyList<Row> rows)
        {
            Rects.Clear();
            foreach (var row in rows)
            {
                if (row.Element is not FrameworkElement fe) { Rects.Add(Rect.Empty); continue; }
                var top = fe.TranslatePoint(new Point(0, 0), Container);
                Rects.Add(new Rect(top, new Size(fe.ActualWidth, fe.ActualHeight)));
            }
        }

        /// <summary>行数没变就沿用快照（见类注释：反复量取会与缺口互相反馈）。</summary>
        public void EnsureSnapshot(IReadOnlyList<Row> rows)
        {
            if (Rects.Count != rows.Count) Snapshot(rows);
        }
    }
}
