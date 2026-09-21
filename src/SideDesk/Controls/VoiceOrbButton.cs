using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SideDesk.Controls;

/// <summary>
/// 圆形语音按钮（#84）：
/// - 常态：圆形底 + 微屏 Logo（main.ico 随包资源，半透明水印）+ 中央"点我说话"；
///   点击切换录音（不再按住），Ctrl+B 等外部路径经 SetRecording 驱动同一套视觉
/// - 录音态：Logo 与文字隐藏，5 根声波柱随麦克风音量震动（OnLevel 由引擎逐帧喂入）
/// - 状态气泡：从按钮右侧弹出带尾巴的 Popup，文本走 Lang.T（i18n 文本模块）
/// </summary>
public sealed class VoiceOrbButton : IDisposable
{
    private const double OrbSize = 56;

    private readonly Border _orb;
    private readonly TextBlock _centerLabel;
    private readonly Image _logo;
    private readonly Canvas _waveCanvas;
    private readonly Rectangle[] _bars = new Rectangle[5];
    private readonly Popup _bubble;
    private readonly TextBlock _bubbleText;
    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly Random _rand = new();
    private readonly double[] _barTargets = new double[5];

    private volatile int _levelBits;   // 最近一次麦克风音量 [0,1] 的位模式（音频线程写、UI 线程读，无撕裂）
    private bool _recording;
    private bool _disposed;

    /// <summary>录音切换请求（true=开始，false=停止）；由 NativeModePanel 接到引擎启停</summary>
    public event Action<bool>? ToggleRequested;

    /// <summary>当前是否录音态。</summary>
    public bool IsRecording => _recording;

    /// <summary>输入音量 [0,1]：引擎每帧回调（音频线程调用，不切线程——仅写一个 int 位模式）</summary>
    public void OnLevel(double level01) => _levelBits = BitConverter.SingleToInt32Bits((float)Math.Clamp(level01, 0, 1));

    private double Level => BitConverter.Int32BitsToSingle(_levelBits);

    public VoiceOrbButton()
    {
        // ---- 声波柱（5 根白色圆角条，录音态显示，随音量长高）----
        _waveCanvas = new Canvas
        {
            Width = 34,
            Height = 26,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        const int barWidth = 4, gap = 3;
        var startX = (34 - (5 * barWidth + 4 * gap)) / 2.0;
        for (var i = 0; i < 5; i++)
        {
            var bar = new Rectangle { Width = barWidth, Height = 4, RadiusX = 2, RadiusY = 2 };
            bar.SetResourceReference(Shape.FillProperty, "BrushAccentText");
            Canvas.SetLeft(bar, startX + i * (barWidth + gap));
            Canvas.SetTop(bar, 11);
            _bars[i] = bar;
            _waveCanvas.Children.Add(bar);
        }

        // ---- 微屏 Logo（随包资源 main.ico，作为圆形底的品牌水印）----
        _logo = new Image
        {
            Source = TryLoadLogo(),
            Width = 34,
            Height = 34,
            Stretch = Stretch.Uniform,
            Opacity = 0.55,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        // ---- 中央文字："点我说话"（描边保证在 Logo 上仍清晰）----
        _centerLabel = new TextBlock
        {
            Text = Framework.Lang.T("voice.orb.tapToTalk"),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 0, Opacity = 0.75 },
        };
        _centerLabel.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentText");

        var content = new Grid();
        content.Children.Add(_logo);
        content.Children.Add(_waveCanvas);
        content.Children.Add(_centerLabel);

        _orb = new Border
        {
            Width = OrbSize,
            Height = OrbSize,
            CornerRadius = new CornerRadius(OrbSize / 2),
            Child = content,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        _orb.SetResourceReference(Border.BackgroundProperty, "BrushAccent");
        _orb.MouseEnter += (_, _) => { if (!_recording) _orb.Opacity = 0.85; };
        _orb.MouseLeave += (_, _) => _orb.Opacity = 1;
        _orb.MouseLeftButtonUp += (_, e) =>
        {
            ToggleRequested?.Invoke(!_recording);
            e.Handled = true;
        };

        // ---- 状态气泡（右侧弹出 + 左指尾巴）----
        _bubbleText = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 200,
        };
        _bubbleText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");

        var bubbleCard = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = _bubbleText,
        };
        bubbleCard.SetResourceReference(Border.BackgroundProperty, "BrushDialogBG");
        bubbleCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");

        var tail = new Polygon
        {
            Points = new PointCollection { new(0, 0), new(7, 5), new(0, 10) },
            VerticalAlignment = VerticalAlignment.Center,
        };
        tail.SetResourceReference(Shape.FillProperty, "BrushDialogBG");

        var bubbleHost = new Grid();
        bubbleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bubbleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(bubbleCard, 0);
        Grid.SetColumn(tail, 1);
        bubbleHost.Children.Add(bubbleCard);
        bubbleHost.Children.Add(tail);

        _bubble = new Popup
        {
            PlacementTarget = _orb,
            Placement = PlacementMode.Right,
            // StaysOpen=true：手动关闭（StaysOpen=false 会捕获鼠标，干扰侧栏工具栏悬停态——同二维码浮层的既有结论）
            StaysOpen = true,
            AllowsTransparency = true,
            VerticalOffset = 14, // 气泡卡片垂直居中于圆形按钮
            Child = bubbleHost,
        };

        _animTimer.Tick += (_, _) => AnimateBars();
    }

    /// <summary>按钮本体（加入面板布局）。</summary>
    public FrameworkElement Element => _orb;

    /// <summary>鼠标悬停提示（由面板注入，含当前热键文案）。</summary>
    public object? Tooltip { get => _orb.ToolTip; set => _orb.ToolTip = value; }

    /// <summary>进入/退出录音态的视觉切换。</summary>
    public void SetRecording(bool on)
    {
        if (_disposed) return;
        _recording = on;
        _logo.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _centerLabel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        _waveCanvas.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            _animTimer.Start();
            ShowBubble(Framework.Lang.T("nativePanel.listening")); // 正在聆听…
        }
        else
        {
            _animTimer.Stop();
            ResetBars();
            HideBubbleAfter(2000);
        }
    }

    /// <summary>显示气泡文本（传已译文本；i18n 键由调用方经 Lang.T 转换）。</summary>
    public void ShowBubble(string text)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text)) return;
        _bubbleText.Text = text;
        _bubble.IsOpen = true;
    }

    /// <summary>关闭气泡。</summary>
    public void HideBubble() => _bubble.IsOpen = false;

    private void HideBubbleAfter(int ms) =>
        _ = System.Threading.Tasks.Task.Delay(ms).ContinueWith(
            _ => _orb.Dispatcher.BeginInvoke(new Action(() => { if (!_recording) _bubble.IsOpen = false; })),
            System.Threading.Tasks.TaskScheduler.Default);

    /// <summary>声波柱高度：随音量长高（无信号时待机脉动，避免看起来像卡死）</summary>
    private void AnimateBars()
    {
        // 语音 RMS 常在 0.02~0.2：×6 增益后才有明显起伏，开根号让小音量也可见
        var drive = Math.Sqrt(Math.Clamp(Level * 6, 0, 1));
        for (var i = 0; i < 5; i++)
        {
            var target = drive > 0.05
                ? 5 + drive * 19 * (0.55 + _rand.NextDouble() * 0.7)
                : 4 + _rand.NextDouble() * 3;
            _barTargets[i] = _barTargets[i] * 0.35 + target * 0.65; // 平滑，避免逐帧跳变
            var h = Math.Max(3, Math.Min(24, _barTargets[i]));
            _bars[i].Height = h;
            Canvas.SetTop(_bars[i], (26 - h) / 2);
        }
    }

    private void ResetBars()
    {
        for (var i = 0; i < 5; i++)
        {
            _bars[i].Height = 4;
            Canvas.SetTop(_bars[i], 11);
            _barTargets[i] = 4;
        }
    }

    /// <summary>加载随包 Logo（csproj 已登记为 WPF Resource）；失败仅影响观感，按钮仍可用</summary>
    private static ImageSource? TryLoadLogo()
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/main.ico");
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Voice", $"语音按钮 Logo 加载失败（按钮功能不受影响）: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
        _bubble.IsOpen = false;
    }
}
