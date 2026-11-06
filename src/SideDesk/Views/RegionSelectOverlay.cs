using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using SideDesk.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;

namespace SideDesk.Views;

/// <summary>
/// 全屏框选覆盖窗（#860「实时截屏」第二步）：盖在已置前的目标窗口上，
/// 鼠标拖出多个矩形（可右键/撤销钮撤掉最后一个），「完成」结束框选。
/// <para>
/// 坐标纪律：预览矩形画在本窗的 WPF 单位里；**提交时**经 TransformToDevice 换成
/// 物理像素、再减去目标窗口 GetWindowRect 原点，得到「相对目标窗口」的矩形——
/// 与 <see cref="LiveShotRegion"/> 的存储口径一致（窗口移动不错位）。
/// </para>
/// <para>
/// 本窗是激活窗（要收 ESC/按键），与 #852 的被动悬浮窗不同：由用户显式发起框选，
/// 抢焦点正是预期行为。Topmost 只为盖住目标窗口，ShowInTaskbar 关闭避免任务栏闪烁。
/// </para>
/// </summary>
internal sealed class RegionSelectOverlay : ThemedWindow
{
    private const double MinRegionDevicePx = 8;   // 小于该尺寸的拖痕视为误触丢弃

    private readonly Canvas _canvas = new();
    private readonly List<LiveShotRegion> _regions = new();
    private readonly List<Rectangle> _rectVisuals = new();
    private readonly TextBlock _countText;
    private readonly Button _undoButton;
    private readonly Button _doneButton;

    private readonly IntPtr _targetHwnd;
    private readonly string _windowTitle;
    private readonly string? _processName;
    private Point _targetOriginDevice;   // 目标窗口左上（物理像素），构造时取一次

    private Point _dragStart;
    private bool _dragging;
    private Rectangle? _preview;

    /// <summary>框选结果（相对目标窗口的物理像素矩形）；DialogResult=true 时非空。</summary>
    public IReadOnlyList<LiveShotRegion> Regions => _regions;

    public RegionSelectOverlay(IntPtr targetHwnd, string windowTitle, string? processName)
    {
        _targetHwnd = targetHwnd;
        _windowTitle = windowTitle;
        _processName = processName;
        NativeMethods.GetWindowRect(targetHwnd, out var trc);
        _targetOriginDevice = new Point(trc.Left, trc.Top);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));   // 近全透明但可命中
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        CloseOnEscape = false;   // ESC 自己处理（要走 DialogResult）

        _countText = new TextBlock
        {
            Text = Framework.Lang.TF("liveShot.regionCount", 0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        UiTokens.SetBrush(_countText, TextBlock.ForegroundProperty, "text.muted");
        _countText.FontSize = UiTokens.Font("small");

        _undoButton = MakeToolbarButton(Framework.Lang.T("liveShot.undo"), false, (_, _) => UndoLast());
        _doneButton = MakeToolbarButton(Framework.Lang.T("common.done"), true, (_, _) => Finish(true));
        var cancelButton = MakeToolbarButton(Framework.Lang.T("common.cancel"), false, (_, _) => Finish(false));

        var hint = new TextBlock
        {
            Text = Framework.Lang.TF("liveShot.overlayHint", windowTitle),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 420
        };
        UiTokens.SetBrush(hint, TextBlock.ForegroundProperty, "text.main");
        hint.FontSize = UiTokens.Font("smallPlus");

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        toolbar.Children.Add(hint);
        toolbar.Children.Add(_countText);
        toolbar.Children.Add(_undoButton);
        toolbar.Children.Add(_doneButton);
        toolbar.Children.Add(cancelButton);

        var toolbarBorder = new Border
        {
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 12, 0, 0),
            CornerRadius = Services.ThemeTokens.Radius(4),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = toolbar
        };
        UiTokens.SetBrush(toolbarBorder, Border.BackgroundProperty, "bg.panel");
        UiTokens.SetBrush(toolbarBorder, Border.BorderBrushProperty, "border");

        var root = new Grid();
        root.Children.Add(_canvas);
        root.Children.Add(toolbarBorder);
        Content = root;

        _canvas.Cursor = Cursors.Cross;
        _canvas.PreviewMouseLeftButtonDown += Canvas_MouseDown;
        _canvas.MouseMove += Canvas_MouseMove;
        _canvas.PreviewMouseLeftButtonUp += Canvas_MouseUp;
        _canvas.PreviewMouseRightButtonUp += (_, _) => UndoLast();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Finish(false); };

        UpdateToolbarState();
    }

    private Button MakeToolbarButton(string text, bool primary, RoutedEventHandler onClick)
    {
        var b = new Button
        {
            Content = text,
            MinWidth = 64,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(10, 4, 10, 4)
        };
        var style = UiTokens.Style(primary ? "button.primary" : "button.standard");
        if (style != null) b.Style = style;
        b.Click += onClick;
        return b;
    }

    private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(_canvas);
        _dragging = true;
        _preview = new Rectangle { StrokeThickness = 1.5, IsHitTestVisible = false };
        UiTokens.SetBrush(_preview, Shape.StrokeProperty, "accent");
        UiTokens.SetBrush(_preview, Shape.FillProperty, "accent");
        _preview.Opacity = 0.3;
        Canvas.SetLeft(_preview, _dragStart.X);
        Canvas.SetTop(_preview, _dragStart.Y);
        _canvas.Children.Add(_preview);
        _canvas.CaptureMouse();
    }

    private void Canvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _preview == null) return;
        var p = e.GetPosition(_canvas);
        Canvas.SetLeft(_preview, Math.Min(p.X, _dragStart.X));
        Canvas.SetTop(_preview, Math.Min(p.Y, _dragStart.Y));
        _preview.Width = Math.Abs(p.X - _dragStart.X);
        _preview.Height = Math.Abs(p.Y - _dragStart.Y);
    }

    private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging || _preview == null) return;
        _dragging = false;
        _canvas.ReleaseMouseCapture();
        var end = e.GetPosition(_canvas);

        var region = ToTargetRelativeRegion(_dragStart, end);
        _canvas.Children.Remove(_preview);
        _preview = null;
        if (region == null) return;   // 误触级别的拖痕，丢弃

        _regions.Add(region);
        _rectVisuals.Add(AddCommittedRectVisual(region));
        UpdateToolbarState();
    }

    /// <summary>WPF 单位的两角 → 相对目标窗口的物理像素矩形；过小返回 null。</summary>
    private LiveShotRegion? ToTargetRelativeRegion(Point a, Point b)
    {
        var src = PresentationSource.FromVisual(this)?.CompositionTarget;
        if (src == null) return null;
        var m = src.TransformToDevice;
        // 本窗左上（物理像素）：TransformToDevice 只给缩放，平移取自身窗口矩形
        NativeMethods.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle(), out var orc);
        double x1 = orc.Left + Math.Min(a.X, b.X) * m.M11;
        double y1 = orc.Top + Math.Min(a.Y, b.Y) * m.M22;
        double x2 = orc.Left + Math.Max(a.X, b.X) * m.M11;
        double y2 = orc.Top + Math.Max(a.Y, b.Y) * m.M22;
        int w = (int)Math.Round(x2 - x1), h = (int)Math.Round(y2 - y1);
        if (w < MinRegionDevicePx || h < MinRegionDevicePx) return null;
        return new LiveShotRegion
        {
            Hwnd = _targetHwnd.ToInt64(),
            WindowTitle = _windowTitle,
            ProcessName = _processName,
            X = (int)Math.Round(x1 - _targetOriginDevice.X),
            Y = (int)Math.Round(y1 - _targetOriginDevice.Y),
            Width = w,
            Height = h
        };
    }

    private Rectangle AddCommittedRectVisual(LiveShotRegion r)
    {
        var src = PresentationSource.FromVisual(this)?.CompositionTarget;
        var m = src?.TransformToDevice ?? Matrix.Identity;
        NativeMethods.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle(), out var orc);
        // 物理像素（相对目标窗口 + 目标原点）→ 本窗 WPF 单位
        double leftWpf = (r.X + _targetOriginDevice.X - orc.Left) / m.M11;
        double topWpf = (r.Y + _targetOriginDevice.Y - orc.Top) / m.M22;
        var rect = new Rectangle { StrokeThickness = 2, IsHitTestVisible = false };
        UiTokens.SetBrush(rect, Shape.StrokeProperty, "accent");
        var fill = TryMakeTranslucent("accent", 0x28);
        if (fill != null) rect.Fill = fill;
        Canvas.SetLeft(rect, leftWpf);
        Canvas.SetTop(rect, topWpf);
        rect.Width = r.Width / m.M11;
        rect.Height = r.Height / m.M22;
        _canvas.Children.Add(rect);
        return rect;
    }

    /// <summary>语义色 → 半透明画刷（经 tokens 注册表解析，不落键字面量/色值字面量）；解析失败返回 null。</summary>
    private static SolidColorBrush? TryMakeTranslucent(string semantic, byte alpha)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", semantic);
        if (key == null) return null;
        if (Application.Current?.TryFindResource(key) is not SolidColorBrush b) return null;
        var c = b.Color;
        var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    private void UndoLast()
    {
        if (_regions.Count == 0) return;
        _regions.RemoveAt(_regions.Count - 1);
        var visual = _rectVisuals[_rectVisuals.Count - 1];
        _rectVisuals.RemoveAt(_rectVisuals.Count - 1);
        _canvas.Children.Remove(visual);
        UpdateToolbarState();
    }

    private void UpdateToolbarState()
    {
        _countText.Text = Framework.Lang.TF("liveShot.regionCount", _regions.Count);
        _doneButton.IsEnabled = _regions.Count > 0;
        _undoButton.IsEnabled = _regions.Count > 0;
    }

    private void Finish(bool ok) => DialogResult = ok;
}
