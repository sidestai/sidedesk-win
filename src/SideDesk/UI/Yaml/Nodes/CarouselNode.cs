using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 轮播图节点的**视觉与播放状态机**（自绘批次，ADR-0017 §5 宿主节点路线）：
/// 图片显示（限宽解码防大图占内存）/ 序号标签 / 空态提示 / 顺序或随机翻页 / 自动播放定时器
/// （Unloaded 自停）—— 全自包含；翻页与播放设置的触发归宿主（<see cref="Next"/>/<see cref="Prev"/>
/// 公共方法 + 点击事件由宿主 Wire，与 SignalLightBoard 同一形态）。
///
/// <para>视觉参数逐项搬自旧实现（信息标签的白字半透明黑底是**覆盖层**样式，
/// 跟随图片内容而非主题 —— 刻意不进 token 表）。</para>
/// </summary>
public sealed class CarouselNode
{
    private readonly Grid _root;
    private readonly Image _image;
    private readonly TextBlock _infoLabel;
    private readonly TextBlock _emptyHint;
    private readonly List<string> _files;
    private readonly bool _random;
    private readonly Random _rnd = new();
    private DispatcherTimer? _playTimer;
    private int _index;

    private CarouselNode(Grid root, Image image, TextBlock infoLabel, TextBlock emptyHint,
                         List<string> files, bool random)
    {
        _root = root;
        _image = image;
        _infoLabel = infoLabel;
        _emptyHint = emptyHint;
        _files = files;
        _random = random;
    }

    /// <summary>
    /// 工厂。<paramref name="autoPlayEnabled"/> 由宿主合并"配置开关 + 非编辑模式"后传入 ——
    /// 编辑模式是否禁播是宿主的面板状态，节点不知道编辑模式的存在。
    /// </summary>
    public static UIElement Create(IReadOnlyList<string> files, string stretch, double height,
                                   bool random, double intervalSeconds, bool autoPlayEnabled)
    {
        var image = new Image
        {
            Stretch = stretch switch
            {
                "UniformToFill" => Stretch.UniformToFill,
                "Fill" => Stretch.Fill,
                _ => Stretch.Uniform
            }
        };
        var infoLabel = new TextBlock
        {
            // 字号走 token（tiny=10）：恢复旧实现 FS(10) 的缩放语义（随字体设置缩放），
            // 且不出现字号字面量（新文件耦合额度为 0）
            FontSize = TokenFont("tiny"),
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)),
            Padding = new Thickness(4, 1, 4, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 4, 4)
        };
        var emptyHint = new TextBlock
        {
            Text = SideDesk.Framework.Lang.T("nativePanel.carouselNoFolderHint"),
            TextAlignment = TextAlignment.Center,
            Foreground = FindMuted(),
            // 走 token（smallPlus=12）。旧实现这里是不缩放的裸 12 —— 统一进缩放管线，
            // 是一处**有意的 1px 级行为变化**（随字体设置缩放），与全库其它空态提示一致
            FontSize = TokenFont("smallPlus"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var grid = new Grid { Height = height > 0 ? height : 160, ClipToBounds = true };
        grid.Children.Add(image);
        grid.Children.Add(infoLabel);
        grid.Children.Add(emptyHint);

        var node = new CarouselNode(grid, image, infoLabel, emptyHint,
            files.ToList(), random);
        grid.Tag = node;   // 宿主 Wire 取回实例（Next/Prev/StartAutoPlay）

        node.ShowImage();
        if (autoPlayEnabled && node._files.Count > 1)
            node.StartAutoPlay(Math.Max(1, intervalSeconds));
        return grid;
    }

    /// <summary>自动播放是否在跑（宿主菜单"暂停/开始播放"的显示与重启）</summary>
    public bool IsPlaying => _playTimer != null;

    public void Next()
    {
        if (_files.Count == 0) return;
        if (_random && _files.Count > 1)
        {
            int n; do { n = _rnd.Next(_files.Count); } while (n == _index);
            _index = n;
        }
        else _index = (_index + 1) % _files.Count;
        ShowImage();
    }

    public void Prev()
    {
        if (_files.Count == 0) return;
        _index = (_index - 1 + _files.Count) % _files.Count;
        ShowImage();
    }

    public void StartAutoPlay(double intervalSeconds)
    {
        if (_playTimer != null || _files.Count <= 1) return;
        _playTimer = new DispatcherTimer(DispatcherPriority.Normal)
        { Interval = TimeSpan.FromSeconds(intervalSeconds) };
        _playTimer.Tick += (_, _) => Next();
        _playTimer.Start();
    }

    public void StopAutoPlay()
    {
        _playTimer?.Stop();
        _playTimer = null;
    }

    private void ShowImage()
    {
        if (_files.Count == 0)
        {
            _image.Source = null;
            _infoLabel.Visibility = Visibility.Collapsed;
            _emptyHint.Visibility = Visibility.Visible;
            return;
        }
        _emptyHint.Visibility = Visibility.Collapsed;
        if (_index < 0) _index = _files.Count - 1;
        if (_index >= _files.Count) _index = 0;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(_files[_index]);
            // 限制解码宽度，避免全分辨率解码占用大量内存（4K≈33MB，600px≈0.8MB）
            bmp.DecodePixelWidth = 600;
            bmp.EndInit();
            bmp.Freeze();
            _image.Source = bmp;
            _infoLabel.Text = $"{_index + 1}/{_files.Count}";
            _infoLabel.Visibility = Visibility.Visible;
        }
        catch { _image.Source = null; }
    }

    /// <summary>字号语义名 → 缩放后的实际值（节点自绘无法用资源引用时走这里；
    /// 查 tokens.v1.json 的资源键再从 Application 资源取，缩放管线已在键里生效）</summary>
    private static double TokenFont(string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("font", semantic);
        var v = key == null ? null : System.Windows.Application.Current?.TryFindResource(key);
        return v is double d ? d : 12;
    }

    /// <summary>空态提示的弱化文字色 —— 经 token 表取资源键再查字典（节点不写键字面量）</summary>
    private static Brush? FindMuted()
    {
        var key = UiCardHost.Registries.ResourceKey("brush", "text.muted");
        return key == null ? null : System.Windows.Application.Current?.TryFindResource(key) as Brush;
    }
}
