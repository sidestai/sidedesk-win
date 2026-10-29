using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace SideDesk.Controls;

/// <summary>
/// 行项「长按拖拽调序」共用基元（#840/#845）：把「长按抓起一行 → 拖动时显示落点横杠 → 松手按落点插入」
/// 收敛成一处，各卡片的行容器挂一次即可（<see cref="Attach"/>）。本基元**只负责交互与落点计算**，
/// 不改数据：顺序落库、云同步、重绘全在调用方的 <see cref="Options.Commit"/> 里。
///
/// <para><b>为什么不用 OLE <c>DoDragDrop</c></b>：行容器小、且行元素为接收文件拖入普遍带 <c>AllowDrop</c>，
/// 各自都是独立落点目标。指针每跨一行，WPF 的命中目标就变，于是只发 <c>DragEnter</c>/<c>DragLeave</c>、
/// <b>从不</b>发 <c>DragOver</c>（它要求目标稳定）——落点确认不了，松手被判为落在目标外
/// （<c>DoDragDrop</c> 返回 <c>None</c>），鼠标停在「禁用」态不恢复（#845）。改用<b>鼠标捕获</b>自驱：
/// 抓起时 <c>CaptureMouse</c>，此后所有 <c>PreviewMouseMove</c>/<c>PreviewMouseLeftButtonUp</c> 都直达容器
/// （即便指针移出容器甚至窗口），落点全程自算，无 OLE 光标、无禁用态残留。</para>
///
/// <para><b>落点横杠用 Adorner 覆盖层</b>：不新增容器 Children、不改行 Margin（拖拽中改布局会让命中判据
/// 自反馈抖动），对任意容器形态（竖向堆叠 / 多列 UniformGrid / Popup 独立可视树）都成立。</para>
///
/// <para><b>命中判据每次移动重量</b>：横杠是覆盖层、不改布局，故每次移动重新量各行矩形都安全
/// （不像旧的「撑 Margin 缺口」那样会与量取互相反馈抖动），落点始终贴合所见布局。</para>
///
/// <para><b>不要求编辑模式</b>：与卡片级拖拽同口径（#93），长按即抓取。等待期内松手 = 普通点击照常，
/// 等待期内移动超系统阈值 = 判为划动取消（见 <see cref="LongPressDrag"/>）。文本框上的长按不抓取
/// （否则选字与光标定位会被拖拽吃掉）。</para>
/// </summary>
internal static class RowDragSort
{
    /// <summary>拖拽数据格式（供文件区等既有处理器识别「这是行拖拽而非文件拖入」；本基元自身走鼠标捕获，不用 OLE）。</summary>
    public const string Format = "SideDesk/RowSort";

    /// <summary>被拖行的淡化不透明度（与卡片级拖拽、快捷项拖拽同一观感值）。</summary>
    private const double DragOpacity = 0.65;

    /// <summary>拖拽载荷：<see cref="Data"/> 的形状由调用方定义（行模型对象或其身份），
    /// <see cref="From"/> 是它在<b>源容器</b>里的行索引。</summary>
    public sealed record Payload(string Family, object Data, FrameworkElement Source, int From);

    /// <summary>一次落点：载荷 + 目标插入位（<b>目标容器</b>的行索引空间，0..行数；行数 = 插到末尾）。</summary>
    public sealed record Drop(Payload Payload, int InsertIndex);

    /// <summary>一行：<see cref="Element"/> 是可视元素（量矩形用），<see cref="Data"/> 是它对应的载荷数据。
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

        /// <summary>按压源资格判定：收到 <c>LongPressDrag.PressInfo.OriginalSource</c>，返回 false = 不抓取。
        /// 供「容器里的行本身还带各自的交互/内层拖拽」时用（如分组内子卡片只在<b>标题栏手柄</b>上抓取，
        /// 避免与子卡片自己的行拖拽抢同一次长按）。</summary>
        public Func<object?, bool>? GrabSource { get; init; }
    }

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "RowDragSortState", typeof(State), typeof(RowDragSort), new PropertyMetadata(null));

    /// <summary>
    /// 给一个行容器挂上长按拖拽调序（幂等：重复挂载只换参数，不重复订阅事件）。
    /// </summary>
    public static void Attach(FrameworkElement container, Options options)
    {
        if (container.GetValue(StateProperty) is State existing) { existing.Opts = options; return; }
        var st = new State(container, options);
        container.SetValue(StateProperty, st);
        LongPressDrag.Attach(container, info => StartDrag(st, info), info => CanGrab(st, info));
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
    /// 落在自己原位（<c>from</c> 或 <c>from+1</c>）时不动 —— 与 <see cref="StartDrag"/> 的无变化短路同一口径。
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
        st.Cancel?.Invoke();   // 上一次拖拽若因意外没收到松手而卡住捕获，这里在下一次按下时强制收尾
        if (st.Opts.Enabled?.Invoke() == false) return false;
        if (st.Opts.GrabSource?.Invoke(info.OriginalSource) == false) return false;
        // 文本框内长按 = 选字/定位光标，不抓取（TextBox 亦派生自 TextBoxBase）
        if (info.OriginalSource is TextBoxBase) return false;
        var rows = st.Opts.Rows();
        if (rows.Count < 2) return false;                                  // 只有一项：无从调序
        return RowIndexAt(rows, st.Container, info.Position) >= 0;          // 按在行间空白/非行元素上不抓取
    }

    /// <summary>
    /// 长按到点后抓起一行，进入<b>鼠标捕获</b>拖拽：此后所有鼠标移动/松手都直达容器（见类注释）。
    /// 拖动时按落点画横杠，松手按横杠位置提交（原位落下则短路不提交）。
    /// 同族（<see cref="Options.Family"/> 非空）时，指针移到<b>其他</b>合法容器上会把落点切到那里（跨组移动）。
    /// </summary>
    private static void StartDrag(State st, LongPressDrag.PressInfo info)
    {
        if (!CanGrab(st, info)) return;
        var rows = st.Opts.Rows();
        var from = RowIndexAt(rows, st.Container, info.Position);
        if (from < 0) return;
        st.Snapshot(rows);
        var grabbed = rows[from].Element as FrameworkElement;
        if (grabbed != null) grabbed.Opacity = DragOpacity;

        var payload = new Payload(st.Opts.Family, rows[from].Data, st.Container, from);
        var win = Window.GetWindow(st.Container);
        st.InsertIndex = -1;

        // 落点横杠跟随「当前落点容器」：切到别的容器时把横杠挪过去（跨组移动）
        State active = st;
        AdornerLayer? barLayer = null;
        InsertionAdorner? bar = null;
        void EnsureBar(State target)
        {
            if (bar != null && ReferenceEquals(bar.AdornedElement, target.Container)) return;
            if (bar != null && barLayer != null) barLayer.Remove(bar);
            barLayer = AdornerLayer.GetAdornerLayer(target.Container);
            bar = new InsertionAdorner(target.Container);
            barLayer?.Add(bar);
        }
        EnsureBar(st);

        var dragging = true;
        bool weCaptured = false;       // 本次是否由容器自己抓取了鼠标（松手时由容器释放）
        bool borrowedCapture = false;  // 本次是否借用子元素（Button）已有的捕获（松手时释放该捕获）

        // 三个处理器先声明后赋值：Cleanup 要退订它们，而 onUp/onLost 又要调 Cleanup（本地函数可前向引用，
        // 但局部变量不可，故先占位声明）。Cleanup 只在赋值后被调用，null! 占位安全。
        MouseEventHandler onMove = null!;
        MouseButtonEventHandler onUp = null!;
        MouseEventHandler onLost = null!;

        void Cleanup()
        {
            if (!dragging) return;
            dragging = false;
            st.Cancel = null;
            st.Container.PreviewMouseMove -= onMove;
            st.Container.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, onUp);
            st.Container.RemoveHandler(UIElement.PreviewMouseUpEvent, onUp);
            win?.RemoveHandler(UIElement.PreviewMouseUpEvent, onUp);
            st.Container.LostMouseCapture -= onLost;
            if (weCaptured && st.Container.IsMouseCaptured) st.Container.ReleaseMouseCapture();
            else if (borrowedCapture && Mouse.Captured != null) Mouse.Capture(null);   // 归还借来的子元素捕获
            if (grabbed != null) grabbed.Opacity = 1;
            if (bar != null && barLayer != null) barLayer.Remove(bar);
            st.InsertIndex = -1;
            active.InsertIndex = -1;
        }

        /// <summary>本次移动的落点：指针下的合法容器（无则回落到源容器）+ 该容器坐标系里的插入位。
        /// 横杠是 Adorner 覆盖层、不改布局，故每次移动重新量矩形都安全（不会像 Margin 缺口那样自反馈抖动）。</summary>
        (State Target, int Index) Locate(MouseEventArgs e)
        {
            var target = win != null ? TargetAt(win, e.GetPosition(win), payload) : null;
            if (target == null) target = st;
            target.Snapshot(target.Opts.Rows());
            var idx = InsertIndexAt(target.Rects, e.GetPosition(target.Container), target.Opts.VerticalFlow());
            return (target, idx);
        }

        onMove = (_, e) =>
        {
            if (!dragging) return;
            var (target, idx) = Locate(e);
            if (!ReferenceEquals(target, active)) { active.InsertIndex = -1; active = target; EnsureBar(target); }
            if (idx != active.InsertIndex)
            {
                active.InsertIndex = idx;
                var (a, b) = BarLine(active, idx, active.Opts.VerticalFlow());
                bar?.Show(a, b);
            }
            e.Handled = true;
        };

        onUp = (_, e) =>
        {
            if (!dragging) return;
            var (target, idx) = Locate(e);
            Cleanup();
            e.Handled = true;
            // 原地落下（插到自己前/后）＝顺序未变：不提交，省掉一次全卡重绘与云推送
            var unchanged = ReferenceEquals(payload.Source, target.Container) && (idx == payload.From || idx == payload.From + 1);
            if (!unchanged) target.Opts.Commit(new Drop(payload, idx));
        };

        // 捕获被外力夺走（如弹窗抢焦点）＝拖拽中断，不提交
        onLost = (_, _) => Cleanup();

        st.Container.PreviewMouseMove += onMove;
        // 松手信号多路兜底、且都用 handledEventsToo:true——即便上游把它标了 Handled 也照收，
        // 杜绝「捕获已抓到容器、却收不到松手」导致的卡死。窗口级 PreviewMouseUp 位于每条隧道路径上，
        // 是最可靠的一路；容器级两路作补充。onUp 靠 dragging 幂等，先到者清理、后到者空转。
        st.Container.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, onUp, true);
        st.Container.AddHandler(UIElement.PreviewMouseUpEvent, onUp, true);
        win?.AddHandler(UIElement.PreviewMouseUpEvent, onUp, true);
        st.Container.LostMouseCapture += onLost;
        st.Cancel = Cleanup;   // 万一所有松手路都没兜住，下一次按下时强制收尾（见 CanGrab）
        // 快捷项行整块是 Button：按下即抢走鼠标捕获。别去夺它的捕获——
        // · Mouse.Capture(容器) 直接转交会失败（IsMouseCaptured=False）；
        // · 先 Mouse.Capture(null) 再 CaptureMouse() 虽能抓到容器，但中途易主会让鼠标设备不再向容器
        //   投递 move/up：横杠不出、松手收不到、捕获卡死（#845 的真因，日志实证「后=True 却无 onMove/onUp」）。
        // 正解：子元素已持捕获时**不夺**——容器是该子元素的祖先，捕获元素的 move/up 沿路由必经容器，
        // 容器照样收得到；松手时在 Cleanup 里把这份借来的捕获释放掉。仅当无人持捕获时才由容器自己抓。
        var hadCapture = Mouse.Captured;
        if (hadCapture == null)
        {
            st.Container.CaptureMouse();
            weCaptured = st.Container.IsMouseCaptured;
        }
        else if (!ReferenceEquals(hadCapture, st.Container))
        {
            borrowedCapture = true;
        }
    }

    /// <summary>指针下最近一个「能接收本次载荷」的行容器（沿树上溯）；找不到返回 null。</summary>
    private static State? TargetAt(Window win, Point winPos, Payload payload)
    {
        for (var d = win.InputHitTest(winPos) as DependencyObject; d != null; d = ParentOf(d))
            if (d is FrameworkElement fe && fe.GetValue(StateProperty) is State s && Accepts(s, payload))
                return s;
        return null;
    }

    /// <summary>
    /// 上溯父级：命中测试可能落在 <see cref="System.Windows.Documents.Run"/> 等<b>内容元素</b>（非 Visual），
    /// 对它调 <see cref="VisualTreeHelper.GetParent"/> 会抛「不是 Visual 或 Visual3D」——这类走逻辑树上溯。
    /// </summary>
    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(d)
            : LogicalTreeHelper.GetParent(d);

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

    // ===== 落点横杠：算出插入位对应的线段（容器坐标系，交给 InsertionAdorner 画） =====

    /// <summary>
    /// 落点横杠的两端点（容器坐标系）。竖向流画一条横线在目标行的前/后缘；横向流画一条竖线在目标格左/右缘。
    /// idx==0 贴首行前缘，idx==Count 贴末行后缘，其余取相邻两行边界的中点。
    /// </summary>
    private static (Point, Point) BarLine(State st, int idx, bool vertical)
    {
        var rects = st.Rects;
        var w = st.Container.ActualWidth;
        var h = st.Container.ActualHeight;
        if (rects.Count == 0) return vertical ? (new Point(0, 0), new Point(w, 0)) : (new Point(0, 0), new Point(0, h));
        if (vertical)
        {
            var y = idx <= 0 ? rects[0].Top
                  : idx >= rects.Count ? rects[^1].Bottom
                  : (rects[idx - 1].Bottom + rects[idx].Top) / 2;
            return (new Point(0, y), new Point(w, y));
        }
        else
        {
            var x = idx <= 0 ? rects[0].Left
                  : idx >= rects.Count ? rects[^1].Right
                  : (rects[idx - 1].Right + rects[idx].Left) / 2;
            return (new Point(x, 0), new Point(x, h));
        }
    }

    /// <summary>一个容器的挂载态（经附加属性挂在容器上，随元素一起被回收）。</summary>
    private sealed class State(FrameworkElement container, Options opts)
    {
        public FrameworkElement Container { get; } = container;
        public Options Opts { get; set; } = opts;
        public List<Rect> Rects { get; } = new();
        public int InsertIndex { get; set; } = -1;

        /// <summary>进行中拖拽的强制收尾器（无进行中拖拽时为 null）。下一次按下时兜底调用，防捕获卡死。</summary>
        public Action? Cancel { get; set; }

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
    }

    /// <summary>
    /// 落点横杠覆盖层：画在被拖容器上，纯视觉、不参与命中测试与布局。
    /// 观感对齐既有拖拽指示条（<c>QuickGroupPanelBuilder.CreateDragIndicator</c> 的 DodgerBlue 3px）。
    /// </summary>
    private sealed class InsertionAdorner : Adorner
    {
        private static readonly Pen BarPen = MakePen();
        private Point _a, _b;
        private bool _visible;

        public InsertionAdorner(UIElement adorned) : base(adorned) => IsHitTestVisible = false;

        private static Pen MakePen()
        {
            var p = new Pen(Brushes.DodgerBlue, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze();
            return p;
        }

        public void Show(Point a, Point b) { _a = a; _b = b; _visible = true; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_visible) return;
            dc.DrawLine(BarPen, _a, _b);
        }
    }
}
