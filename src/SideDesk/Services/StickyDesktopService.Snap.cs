using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace SideDesk.Services;

/// <summary>
/// 桌面便签「磁吸对齐」交互分片（#476：拖动/缩放便签时吸附到其它便签的位置与大小；
/// #478：吸附命中只落位、不画参考线提示）。
///
/// <para><b>为什么自绘手势而不用原生</b>：原生 <c>Window.DragMove</c> 与 WindowChrome 边缘缩放都是
/// 不透明的模态循环，移动/缩放途中无法插入吸附逻辑（在 <c>LocationChanged</c> 里纠偏会与原生循环
/// 互相覆盖导致抖动）。故改为「鼠标捕获 + 屏幕坐标增量」自绘定位：每次 MouseMove 先用纯几何
/// <see cref="SnapMove"/>/<see cref="SnapResize"/> 求出吸附后的矩形再落位。按住 <c>Alt</c> 临时跳过磁吸。</para>
///
/// <para><b>纯几何可单测</b>：<see cref="SnapMove"/>/<see cref="SnapResize"/> 只吃 <see cref="Rect"/> 不碰 UI，
/// 与 <see cref="ResolveGeometry"/> 同一测试口径（见 StickyDesktopSnapTests）。</para>
/// </summary>
public static partial class StickyDesktopService
{
    private const double ResizeGrip = 6;      // 缩放手柄命中宽度（沿用原 WindowChrome 的 6）

    /// <summary>磁吸阈值（DIU）：移动线与他窗对应线距离 ≤ 此值即吸附。</summary>
    internal const double SnapThreshold = 8;

    /// <summary>缩放时被拖动的边（决定哪条边可吸附、哪条对边固定）。</summary>
    [Flags]
    internal enum SnapEdges { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    // ------------------------------------------------------------------
    // 纯几何（可单测）
    // ------------------------------------------------------------------

    /// <summary>
    /// 位置磁吸：把 <paramref name="moving"/> 的 Left/水平中线/Right 与 Top/垂直中线/Bottom 就近吸附到
    /// <paramref name="others"/> 的对应三线（|距离| ≤ threshold 中取最近者），返回调整后的矩形
    /// （#478：不再输出参考线坐标——吸附只落位、不画提示线）。
    /// </summary>
    internal static Rect SnapMove(Rect moving, IReadOnlyList<Rect> others, double threshold = SnapThreshold, Rect? screen = null)
    {
        double left = moving.Left, top = moving.Top;
        double? bx = null, by = null;
        if (others is { Count: > 0 })
        {
            bx = BestAxisSnap(new[] { moving.Left, moving.Left + moving.Width / 2, moving.Right }, others, threshold, true);
            by = BestAxisSnap(new[] { moving.Top, moving.Top + moving.Height / 2, moving.Bottom }, others, threshold, false);
        }
        // 屏幕边 / 侧栏边：仅「边对边」吸附（左↔左、右↔右 / 上↔上、下↔下），不吸中线（避免误吸到屏幕正中）。
        // screen 传工作区（SystemParameters.WorkArea）——它已扣除任务栏与 AppBar 侧栏，故其四边即「屏幕边 + 侧栏内边」磁吸线。
        if (screen is Rect sc)
        {
            bx = Nearer(bx, PickNearest(sc.Left - moving.Left, sc.Right - moving.Right, threshold));
            by = Nearer(by, PickNearest(sc.Top - moving.Top, sc.Bottom - moving.Bottom, threshold));
        }
        if (bx != null) left = moving.Left + bx.Value;
        if (by != null) top = moving.Top + by.Value;
        return new Rect(left, top, moving.Width, moving.Height);
    }

    // 两候选位移中取 |delta| 最小且 ≤ threshold 者（都超阈值返回 null）。
    private static double? PickNearest(double a, double b, double threshold)
    {
        double? best = null; double bestAbs = double.MaxValue;
        foreach (var d in new[] { a, b }) { double abs = Math.Abs(d); if (abs <= threshold && abs < bestAbs) { bestAbs = abs; best = d; } }
        return best;
    }

    // 两个可空位移取更接近 0 者（null 安全）：他窗吸附与屏幕/侧栏边吸附谁更近用谁。
    private static double? Nearer(double? a, double? b)
    {
        if (a == null) return b;
        if (b == null) return a;
        return Math.Abs(a.Value) <= Math.Abs(b.Value) ? a : b;
    }

    // 单轴就近吸附：moving 三锚点 vs 每个 other 三锚点，取 |delta| 最小且 ≤ threshold 者。
    // 返回施加到 moving 起点的位移；horizontal=true 走 X 轴（Left/CX/Right）。
    private static double? BestAxisSnap(double[] movingAnchors, IReadOnlyList<Rect> others, double threshold, bool horizontal)
    {
        double? best = null;
        double bestAbs = double.MaxValue;
        foreach (var o in others)
        {
            double[] oa = horizontal
                ? new[] { o.Left, o.Left + o.Width / 2, o.Right }
                : new[] { o.Top, o.Top + o.Height / 2, o.Bottom };
            foreach (var b in oa)
                foreach (var a in movingAnchors)
                {
                    double delta = b - a;         // 让 moving 锚点 a 对齐到 b 所需的位移
                    double abs = Math.Abs(delta);
                    if (abs <= threshold && abs < bestAbs) { bestAbs = abs; best = delta; }
                }
        }
        return best;
    }

    /// <summary>
    /// 大小磁吸：缩放时把被拖动的边（<paramref name="edges"/>）就近吸附到其它便签的对应边，
    /// 或吸附到「宽/高与他窗相等」的位置（对边固定不动，仅改被拖动边）。
    /// </summary>
    internal static Rect SnapResize(Rect proposed, IReadOnlyList<Rect> others, SnapEdges edges, double threshold = SnapThreshold, Rect? screen = null)
    {
        double left = proposed.Left, top = proposed.Top, right = proposed.Right, bottom = proposed.Bottom;
        bool hasOthers = others is { Count: > 0 };
        // 被拖动的边除了吸他窗，还可吸屏幕/侧栏边（工作区对应边）；无他窗时仅屏幕边也生效。
        if ((edges & SnapEdges.Right) != 0)
        {
            var t = hasOthers ? BuildTargets(others, left, true, false, true) : new List<double>();
            if (screen is Rect sc) t.Add(sc.Right);
            var at = BestEdgeSnap(right, t, threshold);
            if (at != null) right = at.Value;
        }
        if ((edges & SnapEdges.Left) != 0)
        {
            var t = hasOthers ? BuildTargets(others, right, true, true, true) : new List<double>();
            if (screen is Rect sc) t.Add(sc.Left);
            var at = BestEdgeSnap(left, t, threshold);
            if (at != null) left = at.Value;
        }
        if ((edges & SnapEdges.Bottom) != 0)
        {
            var t = hasOthers ? BuildTargets(others, top, false, false, true) : new List<double>();
            if (screen is Rect sc) t.Add(sc.Bottom);
            var at = BestEdgeSnap(bottom, t, threshold);
            if (at != null) bottom = at.Value;
        }
        if ((edges & SnapEdges.Top) != 0)
        {
            var t = hasOthers ? BuildTargets(others, bottom, false, true, true) : new List<double>();
            if (screen is Rect sc) t.Add(sc.Top);
            var at = BestEdgeSnap(top, t, threshold);
            if (at != null) top = at.Value;
        }
        double w = Math.Max(MinSize, right - left);
        double h = Math.Max(MinSize, bottom - top);
        return new Rect(left, top, w, h);
    }

    // 收集某轴上可吸附的目标线：他窗两条边；matchSize 时再加「fixedEdge ± 他窗尺寸」（宽/高相等）。
    // horizontal=true 取 Left/Right（配 fixedEdge=对边 left/right）；否则取 Top/Bottom。fromFar：对边在远端（减而非加）。
    private static List<double> BuildTargets(IReadOnlyList<Rect> others, double fixedEdge, bool horizontal, bool fromFar, bool matchSize)
    {
        var t = new List<double>();
        foreach (var o in others)
        {
            if (horizontal) { t.Add(o.Left); t.Add(o.Right); if (matchSize) t.Add(fromFar ? fixedEdge - o.Width : fixedEdge + o.Width); }
            else { t.Add(o.Top); t.Add(o.Bottom); if (matchSize) t.Add(fromFar ? fixedEdge - o.Height : fixedEdge + o.Height); }
        }
        return t;
    }

    private static double? BestEdgeSnap(double movingEdge, List<double> targets, double threshold)
    {
        double? best = null;
        double bestAbs = double.MaxValue;
        foreach (var t in targets) { double abs = Math.Abs(movingEdge - t); if (abs <= threshold && abs < bestAbs) { bestAbs = abs; best = t; } }
        return best;
    }

    // ------------------------------------------------------------------
    // 手势接线：自绘拖动 / 缩放
    // ------------------------------------------------------------------

    /// <summary>自绘标题栏拖动：鼠标捕获 + 屏幕坐标增量定位，移动途中实时磁吸到其它便签（#478：不画参考线）。</summary>
    internal static void BeginDrag(Window win, FrameworkElement handle, MouseButtonEventArgs e, string selfId)
    {
        var startCursor = CursorScreenDiu(handle, e.GetPosition(handle));
        double startLeft = win.Left, startTop = win.Top, w = win.Width, h = win.Height;
        var workArea = SystemParameters.WorkArea;   // 屏幕/侧栏磁吸边（工作区已扣除任务栏与 AppBar 侧栏）；拖动开始取一次，避免逐帧原生调用

        MouseEventHandler onMove = null!; MouseButtonEventHandler onUp = null!; MouseEventHandler onLost = null!;
        void Cleanup() { handle.MouseMove -= onMove; handle.MouseLeftButtonUp -= onUp; handle.LostMouseCapture -= onLost; }
        onMove = (_, ev) =>
        {
            var cur = CursorScreenDiu(handle, ev.GetPosition(handle));
            double left = startLeft + (cur.X - startCursor.X);
            double top = startTop + (cur.Y - startCursor.Y);
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) { win.Left = left; win.Top = top; return; }   // Alt 临时跳过磁吸
            var snap = SnapMove(new Rect(left, top, w, h), OtherRects(selfId), SnapThreshold, workArea);
            win.Left = snap.Left; win.Top = snap.Top;
        };
        onUp = (_, _) => { Cleanup(); try { handle.ReleaseMouseCapture(); } catch { } };  // 静默: 释放鼠标捕获失败无副作用（窗口已随拖动落位）
        onLost = (_, _) => Cleanup();
        handle.MouseMove += onMove; handle.MouseLeftButtonUp += onUp; handle.LostMouseCapture += onLost;
        handle.CaptureMouse();
    }

    /// <summary>装 8 向缩放手柄（4 边 + 4 角）到窗口内容 Grid，覆盖在各边上、置于最上层。</summary>
    internal static void InstallResizeGrips(Window win, Grid host, string selfId)
    {
        AddGrip(win, host, selfId, SnapEdges.Left, Cursors.SizeWE, HorizontalAlignment.Left, VerticalAlignment.Stretch, ResizeGrip, double.NaN);
        AddGrip(win, host, selfId, SnapEdges.Right, Cursors.SizeWE, HorizontalAlignment.Right, VerticalAlignment.Stretch, ResizeGrip, double.NaN);
        AddGrip(win, host, selfId, SnapEdges.Top, Cursors.SizeNS, HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, ResizeGrip);
        AddGrip(win, host, selfId, SnapEdges.Bottom, Cursors.SizeNS, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, ResizeGrip);
        AddGrip(win, host, selfId, SnapEdges.Left | SnapEdges.Top, Cursors.SizeNWSE, HorizontalAlignment.Left, VerticalAlignment.Top, ResizeGrip, ResizeGrip);
        AddGrip(win, host, selfId, SnapEdges.Right | SnapEdges.Bottom, Cursors.SizeNWSE, HorizontalAlignment.Right, VerticalAlignment.Bottom, ResizeGrip, ResizeGrip);
        AddGrip(win, host, selfId, SnapEdges.Right | SnapEdges.Top, Cursors.SizeNESW, HorizontalAlignment.Right, VerticalAlignment.Top, ResizeGrip, ResizeGrip);
        AddGrip(win, host, selfId, SnapEdges.Left | SnapEdges.Bottom, Cursors.SizeNESW, HorizontalAlignment.Left, VerticalAlignment.Bottom, ResizeGrip, ResizeGrip);
    }

    private static void AddGrip(Window win, Grid host, string selfId, SnapEdges edges, Cursor cursor,
        HorizontalAlignment ha, VerticalAlignment va, double width, double height)
    {
        var grip = new Border
        {
            Background = Brushes.Transparent,   // 透明但可命中（承担缩放手势）
            Cursor = cursor,
            HorizontalAlignment = ha,
            VerticalAlignment = va,
            Width = width,      // NaN = 自适应（Stretch 方向）
            Height = height,
        };
        Grid.SetRow(grip, 0); Grid.SetRowSpan(grip, 2);
        grip.MouseLeftButtonDown += (_, e) => BeginResize(win, grip, e, selfId, edges);
        host.Children.Add(grip);
    }

    /// <summary>自绘缩放：按被拖动的边用屏幕增量改矩形，钳最小尺寸后磁吸落位（#478：不画参考线）。</summary>
    private static void BeginResize(Window win, FrameworkElement grip, MouseButtonEventArgs e, string selfId, SnapEdges edges)
    {
        var startCursor = CursorScreenDiu(grip, e.GetPosition(grip));
        double L0 = win.Left, T0 = win.Top, R0 = win.Left + win.Width, B0 = win.Top + win.Height;
        var workArea = SystemParameters.WorkArea;   // 屏幕/侧栏磁吸边（同 BeginDrag）；缩放开始取一次

        MouseEventHandler onMove = null!; MouseButtonEventHandler onUp = null!; MouseEventHandler onLost = null!;
        void Cleanup() { grip.MouseMove -= onMove; grip.MouseLeftButtonUp -= onUp; grip.LostMouseCapture -= onLost; }
        onMove = (_, ev) =>
        {
            var cur = CursorScreenDiu(grip, ev.GetPosition(grip));
            double dx = cur.X - startCursor.X, dy = cur.Y - startCursor.Y;
            double left = L0, top = T0, right = R0, bottom = B0;
            if ((edges & SnapEdges.Left) != 0) left = L0 + dx;
            if ((edges & SnapEdges.Right) != 0) right = R0 + dx;
            if ((edges & SnapEdges.Top) != 0) top = T0 + dy;
            if ((edges & SnapEdges.Bottom) != 0) bottom = B0 + dy;
            // 最小尺寸钳制（对边固定）
            if (right - left < MinSize) { if ((edges & SnapEdges.Left) != 0) left = right - MinSize; else right = left + MinSize; }
            if (bottom - top < MinSize) { if ((edges & SnapEdges.Top) != 0) top = bottom - MinSize; else bottom = top + MinSize; }
            var proposed = new Rect(left, top, right - left, bottom - top);
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) { ApplyRect(win, proposed); return; }
            ApplyRect(win, SnapResize(proposed, OtherRects(selfId), edges, SnapThreshold, workArea));
        };
        onUp = (_, _) => { Cleanup(); try { grip.ReleaseMouseCapture(); } catch { } };  // 静默: 释放鼠标捕获失败无副作用（窗口已随缩放落位）
        onLost = (_, _) => Cleanup();
        grip.MouseMove += onMove; grip.MouseLeftButtonUp += onUp; grip.LostMouseCapture += onLost;
        grip.CaptureMouse();
        e.Handled = true;
    }

    private static void ApplyRect(Window win, Rect r)
    {
        win.Width = r.Width; win.Height = r.Height; win.Left = r.Left; win.Top = r.Top;
    }

    /// <summary>其它已打开桌面便签的屏幕矩形（排除自身），供磁吸参照。</summary>
    private static List<Rect> OtherRects(string selfId)
    {
        var list = new List<Rect>();
        foreach (var kv in _open)
        {
            if (kv.Key == selfId) continue;
            var w = kv.Value.Window;
            if (w == null) continue;
            list.Add(new Rect(w.Left, w.Top, w.Width, w.Height));
        }
        return list;
    }

    /// <summary>把「相对某元素」的鼠标点换算成屏幕 DIU 坐标：PointToScreen 得设备像素，再经 TransformFromDevice 转 DIU（跨 DPI 一致）。</summary>
    private static Point CursorScreenDiu(FrameworkElement refEl, Point relative)
    {
        var device = refEl.PointToScreen(relative);
        var src = PresentationSource.FromVisual(refEl);
        var m = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        return m.Transform(device);
    }
}
