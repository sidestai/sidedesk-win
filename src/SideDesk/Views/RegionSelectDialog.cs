using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SideDesk.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;

namespace SideDesk.Views;

/// <summary>
/// 框选截屏区域对话框（#860 第二步）。
/// <para>
/// 为什么不是透明覆盖层：早先的实现是一个 <c>AllowsTransparency</c> 的全屏覆盖窗，盖在目标窗口上
/// 直接框选。但分层窗口按合成 alpha 做 OS 级命中，近全透明像素对鼠标「穿透」，框选时点击会落到
/// 下方目标窗口（拖动目标窗口本身）。改为：先把目标窗口整幅截下来（<see cref="UI.LiveShotCapture.CaptureWindow"/>），
/// 在这张<b>静态截图</b>上画框——本窗是不透明普通窗口，不存在穿透；内容也已冻结，框选更稳。
/// </para>
/// <para>
/// 坐标纪律：底图 <c>PixelWidth/Height</c> 即目标窗口物理像素尺寸。用户在本窗 DIP 空间拖拽，
/// 提交时除以显示缩放 <see cref="_scale"/> 换回位图像素，也就是「相对窗口左上」的物理像素——
/// 与 <see cref="LiveShotRegion"/> 存储口径一致（窗口移动不错位）。
/// </para>
/// </summary>
internal sealed class RegionSelectDialog : ThemedWindow
{
    private const double MinRegionPx = 8;   // 小于该尺寸（物理像素）的拖痕视为误触丢弃

    private readonly BitmapSource _bitmap;
    private readonly double _scale;         // 位图像素 → 本窗 DIP 的显示缩放

    private readonly Canvas _canvas = new();
    private readonly List<LiveShotRegion> _regions = new();
    private readonly List<Rectangle> _rectVisuals = new();
    private readonly TextBlock _countText;
    private readonly Button _undoButton;
    private readonly Button _doneButton;

    private readonly IntPtr _targetHwnd;
    private readonly string _windowTitle;
    private readonly string? _processName;
    private readonly UI.LiveShotTargetIdentity? _targetIdentity;

    private Point _dragStart;
    private bool _dragging;
    private Rectangle? _preview;

    /// <summary>框选结果（相对目标窗口的物理像素矩形）；DialogResult=true 时非空。</summary>
    public IReadOnlyList<LiveShotRegion> Regions => _regions;

    public RegionSelectDialog(BitmapSource windowBitmap, string windowTitle, IntPtr targetHwnd, string? processName)
    {
        _bitmap = windowBitmap;
        _targetHwnd = targetHwnd;
        _windowTitle = windowTitle;
        _processName = processName;
        _targetIdentity = UI.LiveShotTargetIdentity.Capture(_targetHwnd);

        Title = Framework.Lang.T("liveShot.selectTitle");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        CloseOnEscape = true;

        // 显示缩放：整幅截图缩放到不超过工作区（预留工具栏与边距），且不放大小图（上限 1:1）
        var work = SystemParameters.WorkArea;
        double availW = Math.Max(200, work.Width - 48);
        double availH = Math.Max(200, work.Height - 132);
        _scale = Math.Min(availW / _bitmap.PixelWidth, availH / _bitmap.PixelHeight);
        if (_scale > 1) _scale = 1;
        if (_scale <= 0) _scale = 1;
        double displayW = _bitmap.PixelWidth * _scale;
        double displayH = _bitmap.PixelHeight * _scale;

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
            MaxWidth = 460
        };
        UiTokens.SetBrush(hint, TextBlock.ForegroundProperty, "text.main");
        hint.FontSize = UiTokens.Font("smallPlus");

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(_countText);
        actions.Children.Add(_undoButton);
        actions.Children.Add(_doneButton);
        actions.Children.Add(cancelButton);

        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(hint, 0);
        Grid.SetColumn(actions, 1);
        toolbar.Children.Add(hint);
        toolbar.Children.Add(actions);

        // 截图 + 覆盖其上的画布（同尺寸）；画布带透明背景以便命中拖拽（普通窗口不穿透）
        var imgGrid = new Grid { Width = displayW, Height = displayH };
        var image = new Image
        {
            Source = _bitmap,
            Stretch = Stretch.Fill,
            Width = displayW,
            Height = displayH
        };
        _canvas.Width = displayW;
        _canvas.Height = displayH;
        _canvas.Background = Brushes.Transparent;
        _canvas.Cursor = Cursors.Cross;
        imgGrid.Children.Add(image);
        imgGrid.Children.Add(_canvas);

        var imgBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = Services.ThemeTokens.Radius(4),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = imgGrid
        };
        UiTokens.SetBrush(imgBorder, Border.BorderBrushProperty, "border");

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(imgBorder, 1);
        root.Children.Add(toolbar);
        root.Children.Add(imgBorder);
        Content = root;

        _canvas.PreviewMouseLeftButtonDown += Canvas_MouseDown;
        _canvas.MouseMove += Canvas_MouseMove;
        _canvas.PreviewMouseLeftButtonUp += Canvas_MouseUp;
        _canvas.PreviewMouseRightButtonUp += (_, _) => UndoLast();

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

        var region = ToRegion(_dragStart, end);
        _canvas.Children.Remove(_preview);
        _preview = null;
        if (region == null) return;   // 误触级别的拖痕，丢弃

        _regions.Add(region);
        _rectVisuals.Add(AddCommittedRectVisual(region));
        UpdateToolbarState();
    }

    /// <summary>本窗 DIP 的两角 → 相对目标窗口的物理像素矩形；过小返回 null。</summary>
    private LiveShotRegion? ToRegion(Point a, Point b)
    {
        double x1 = Math.Min(a.X, b.X) / _scale;
        double y1 = Math.Min(a.Y, b.Y) / _scale;
        double x2 = Math.Max(a.X, b.X) / _scale;
        double y2 = Math.Max(a.Y, b.Y) / _scale;
        int x = (int)Math.Round(x1), y = (int)Math.Round(y1);
        int w = (int)Math.Round(x2 - x1), h = (int)Math.Round(y2 - y1);
        if (w < MinRegionPx || h < MinRegionPx) return null;
        x = Math.Clamp(x, 0, _bitmap.PixelWidth - 1);
        y = Math.Clamp(y, 0, _bitmap.PixelHeight - 1);
        w = Math.Min(w, _bitmap.PixelWidth - x);
        h = Math.Min(h, _bitmap.PixelHeight - y);
        if (w < MinRegionPx || h < MinRegionPx) return null;
        return new LiveShotRegion
        {
            Hwnd = _targetHwnd.ToInt64(),
            WindowTitle = _windowTitle,
            ProcessName = _processName,
            X = x,
            Y = y,
            Width = w,
            Height = h,
            OriginDeviceId = _targetIdentity?.DeviceId ?? "",
            TargetProcessId = _targetIdentity?.ProcessId ?? 0,
            TargetProcessStartTimeTicks = _targetIdentity?.ProcessStartTimeTicks ?? 0,
            TargetWindowClass = _targetIdentity?.WindowClass ?? ""
        };
    }

    private Rectangle AddCommittedRectVisual(LiveShotRegion r)
    {
        var rect = new Rectangle { StrokeThickness = 2, IsHitTestVisible = false };
        UiTokens.SetBrush(rect, Shape.StrokeProperty, "accent");
        var fill = TryMakeTranslucent("accent", 0x28);
        if (fill != null) rect.Fill = fill;
        Canvas.SetLeft(rect, r.X * _scale);
        Canvas.SetTop(rect, r.Y * _scale);
        rect.Width = r.Width * _scale;
        rect.Height = r.Height * _scale;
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
