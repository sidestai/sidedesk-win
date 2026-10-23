using SideDesk.Framework;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SideDesk.Controls;

/// <summary>
/// 方形圆角语音按钮（#84）：
/// - 常态：纯色（主题 accent，BrushAccent）圆角矩形底 + 中央"点我说话"；
///   点击切换录音（不再按住），Ctrl+B 等外部路径经 SetRecording 驱动同一套视觉
/// - 录音态：文字隐藏，5 根声波柱随麦克风音量震动（OnLevel 由引擎逐帧喂入）
/// - 状态气泡：从按钮右侧弹出带尾巴的 Popup，文本走 Lang.T（i18n 文本模块）
/// - 2026-09-21 用户定稿：底色用纯色不用 Logo 水印（Logo 版观感像贴了个白方块）
/// </summary>
public sealed class VoiceOrbButton : IDisposable
{
    /// <summary>按钮高度（宽度撑满宿主容器，方形圆角而非正圆）</summary>
    private const double OrbHeight = 40;
    /// <summary>圆角半径（方形圆角）</summary>
    private const double OrbRadius = 10;

    /// <summary>左指尾（弹层在按钮右侧时用，尖头朝左指向按钮）</summary>
    private static readonly PointCollection LeftPointingTail = new() { new(7, 0), new(0, 5), new(7, 10) };
    /// <summary>右指尾（弹层被自动翻到按钮左侧时用）</summary>
    private static readonly PointCollection RightPointingTail = new() { new(0, 0), new(7, 5), new(0, 10) };

    private readonly Border _orb;
    private readonly TextBlock _centerLabel;
    private readonly Canvas _waveCanvas;
    private readonly Rectangle[] _bars = new Rectangle[5];
    private readonly Popup _bubble;
    private readonly Grid _bubbleHost;
    private readonly Border _bubbleCard;
    private readonly Polygon _bubbleTail;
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

        // ---- 中央文字："点我说话"（浅阴影兜底：自定义主题可能给出浅色 accent）----
        _centerLabel = new TextBlock
        {
            Text = Framework.Lang.T("voice.orb.tapToTalk"),
            FontSize = Services.ThemeTokens.FontSize(10),
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 4, ShadowDepth = 0, Opacity = 0.75 },
        };
        _centerLabel.SetResourceReference(TextBlock.ForegroundProperty, "BrushAccentText");

        var content = new Grid();
        content.Children.Add(_waveCanvas);
        content.Children.Add(_centerLabel);

        _orb = new Border
        {
            Height = OrbHeight,
            CornerRadius = new CornerRadius(OrbRadius),
            HorizontalAlignment = HorizontalAlignment.Stretch,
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
            FontSize = Services.ThemeTokens.FontSize(11),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 200,
        };
        _bubbleText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");

        _bubbleCard = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = _bubbleText,
        };
        _bubbleCard.SetResourceReference(Border.BackgroundProperty, "BrushDialogBG");
        _bubbleCard.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");

        // 尾巴默认左指（弹层在按钮右侧，尖头朝按钮）——尾形在 TailPoints(左指/右指) 里，弹层实际落在
        // 按钮哪一侧由 Opened 时实测决定（贴屏幕右缘的侧栏会触发 WPF 自动翻边，尾巴要跟着翻）
        _bubbleTail = new Polygon
        {
            Points = LeftPointingTail,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-1, 0, 0, 0), // 与卡片边框重叠 1px，避免接缝处露出底色
        };
        _bubbleTail.SetResourceReference(Shape.FillProperty, "BrushDialogBG");

        var bubbleHost = new Grid();
        bubbleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bubbleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bubbleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_bubbleCard, 1);
        bubbleHost.Children.Add(_bubbleCard);
        bubbleHost.Children.Add(_bubbleTail);
        _bubbleHost = bubbleHost;

        _bubble = new Popup
        {
            PlacementTarget = _orb,
            Placement = PlacementMode.Right,
            // StaysOpen=true：手动关闭（StaysOpen=false 会捕获鼠标，干扰侧栏工具栏悬停态——同二维码浮层的既有结论）
            StaysOpen = true,
            AllowsTransparency = true,
            VerticalOffset = 6, // 气泡卡片垂直居中于方形按钮（高 40）
            Child = bubbleHost,
        };
        _bubble.Opened += (_, _) => UpdateTailSide();

        _animTimer.Tick += (_, _) => AnimateBars();
    }

    /// <summary>按钮本体（加入面板布局）。</summary>
    public FrameworkElement Element => _orb;

    /// <summary>鼠标悬停提示（由面板注入，含当前热键文案）。</summary>
    public object? Tooltip { get => _orb.ToolTip; set => _orb.ToolTip = value; }

    // 录音态进程级计量（#781）：SetRecording 是所有录音路径（热键/按钮/远程）的视觉总闸，
    // 在此维护计数，供全局键盘钩子在**钩子线程**判定「是否有语音在录音」以决定 ESC 是否取消。
    // 钩子回调不能跨线程访问 WPF 对象，故用 Interlocked 静态计量而非遍历控件树。
    private static int _activeRecordingOrbs;

    /// <summary>是否有任一语音圆钮处于录音态（线程安全，供全局钩子跨线程读取，#781）。</summary>
    public static bool AnyRecording => System.Threading.Volatile.Read(ref _activeRecordingOrbs) > 0;

    /// <summary>进入/退出录音态的视觉切换。</summary>
    public void SetRecording(bool on)
    {
        if (_disposed) return;
        // 仅真实跳变维护计量，重复调用（如停止路径与 Completed 都置 false）不会让计数漂移（#781）
        if (_recording != on)
        {
            if (on) System.Threading.Interlocked.Increment(ref _activeRecordingOrbs);
            else System.Threading.Interlocked.Decrement(ref _activeRecordingOrbs);
        }
        _recording = on;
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

    /// <summary>
    /// 按弹层实际落点摆尾巴（#83 用户反馈：尾巴跑到气泡右侧，背对按钮）：
    /// PlacementMode.Right 在贴屏幕右缘时会自动翻到左侧，尾巴必须跟着翻，否则永远指着远离按钮的方向。
    /// 判定用屏幕坐标实测——比推断 WPF 的翻边规则可靠。
    /// </summary>
    private void UpdateTailSide()
    {
        try
        {
            var orbRight = _orb.PointToScreen(new Point(_orb.ActualWidth, 0)).X;
            var popupLeft = _bubbleHost.PointToScreen(new Point(0, 0)).X;
            var popupOnRight = popupLeft >= orbRight - 1; // 弹层在按钮右侧 → 尾巴在左
            Grid.SetColumn(_bubbleTail, popupOnRight ? 0 : 2); // 三列布局 [尾][卡片][尾]：卡片恒在第 1 列
            _bubbleTail.Points = popupOnRight ? LeftPointingTail : RightPointingTail;
            _bubbleTail.Margin = popupOnRight ? new Thickness(-1, 0, 0, 0) : new Thickness(0, 0, -1, 0);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("Voice", $"气泡尾巴方位判定失败（保持默认左指）: {ex.Message}");
        }
    }

    private void HideBubbleAfter(int ms) =>
        _ = System.Threading.Tasks.Task.Delay(ms).ContinueWith(
            _ => UiDispatch.Post(new Action(() => { if (!_recording) _bubble.IsOpen = false; })),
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _animTimer.Stop();
        _bubble.IsOpen = false;
    }
}
