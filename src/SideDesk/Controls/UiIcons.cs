using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SideDesk.UI.Yaml;

namespace SideDesk.Controls;

/// <summary>
/// 通用界面图标的**矢量**唯一来源（红线 10：图标一律 SVG/Path，禁 emoji —— 2026-09-30 定；
/// issue #252 执行缺口的第一批）。与 <see cref="BrandIcons"/> 的分工：那个管**模型厂商品牌**图标，
/// 这个管**功能语义**图标（卡片目录、文件区、对话框按钮前缀）。
///
/// <para><b>与 emoji 的差别（可见的外观变化，issue #252 已定夺）</b>：彩色 emoji 由系统 emoji 字体
/// 渲染，随平台/字体版本变样；这里的单色 path 随主题填色，深浅色皮肤都成立。</para>
///
/// <para><b>命名即语义</b>：调用方给语义名（<c>folder</c>/<c>timer</c>/…），不给字形。24×24 viewBox，
/// 尺寸与填色由调用方给（默认正文色，随主题）。多段路径一律**同向并列**，重叠会互相挖空
/// （WPF 的 <see cref="Geometry.Parse"/> 默认 EvenOdd 填充规则）—— 需要"挖洞"时正是靠这条。</para>
///
/// <para><b>门禁</b>：本文件不出现资源键字面量与数值字号（主题耦合额度保持 0），颜色只经
/// <see cref="UiTokens.SetBrush"/> 的语义名。</para>
/// </summary>
internal static class UiIcons
{
    private const double ViewBox = 24.0;

    /// <summary>语义名 → path 数据（可多段）。</summary>
    private static readonly Dictionary<string, string[]> Paths = new()
    {
        // ---- 添加卡片目录（原 NativeModePanel.AddCards 的 22 处 emoji）----
        ["group"] = new[] { "M4 4h7v7H4z M13 4h7v7h-7z M4 13h7v7H4z M13 13h7v7h-7z" },
        ["notes"] = new[] { "M5 3h11l3 3v15H5z M8 9h8v1.6H8z M8 13h8v1.6H8z M8 17h5v1.6H8z" },
        ["folder"] = new[] { "M3 5h6l2 2h10a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z" },
        ["openFolder"] = new[] { "M2 7h7l2 2h9a2 2 0 0 1 2 2v1H2z M2 12h20l-2.2 7.2a2 2 0 0 1-1.9 1.4H4.1a2 2 0 0 1-1.9-1.4z" },
        ["file"] = new[] { "M6 3h8l4 4v14H6z M9 12h6v1.6H9z M9 16h6v1.6H9z" },
        ["bucket"] = new[] { "M4 5c0-1.7 3.6-3 8-3s8 1.3 8 3v14c0 1.7-3.6 3-8 3s-8-1.3-8-3z M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3v1.6c0 1.6-3.5 2.8-8 2.8s-8-1.2-8-2.8z" },
        ["video"] = new[] { "M3 6h12v12H3z M16 10l5-3v10l-5-3z" },
        ["audio"] = new[] { "M9 6v9.2A2.9 2.9 0 1 0 10.6 18V10h6V6z M15.5 3h4v3h-4z" },
        ["presentation"] = new[] { "M3 4h18v11H3z M11.2 15h1.6v4h-1.6z M8 20h8v1.6H8z" },
        ["code"] = new[] { "M9.6 7.4 4.6 12l5 4.6-1.1 1.2L2.3 12l6.2-5.8z M14.4 7.4l5 4.6-5 4.6 1.1 1.2L21.7 12l-6.2-5.8z" },
        ["gear"] = new[] { "M12 8.4a3.6 3.6 0 1 1 0 7.2 3.6 3.6 0 0 1 0-7.2z M10.6 2h2.8l.5 2.6 2 .8 2.3-1.3 2 2-1.3 2.3.8 2 2.6.5v2.8l-2.6.5-.8 2 1.3 2.3-2 2-2.3-1.3-2 .8-.5 2.6h-2.8l-.5-2.6-2-.8-2.3 1.3-2-2 1.3-2.3-.8-2L2 13.4v-2.8l2.6-.5.8-2L4.1 5.8l2-2 2.3 1.3 2-.8z" },
        ["cloud"] = new[] { "M7 19a4.5 4.5 0 0 1 .3-9 5.6 5.6 0 0 1 10.7-1.3A4 4 0 0 1 17 19z" },
        ["bolt"] = new[] { "M13 2L4 14h6l-1 8 9-12h-6z" },
        ["tomato"] = new[] { "M12 7a7 7 0 1 1 0 14 7 7 0 0 1 0-14z M11 3h2v4h-2z M8.6 4.2 12 6.4 10.9 8 7.5 5.8z" },
        ["diamond"] = new[] { "M12 2l10 10-10 10L2 12z" },
        ["todo"] = new[] { "M3 3h18v18H3z M10.2 16.6 5.8 12.2l1.7-1.7 2.7 2.7 6.4-6.4 1.7 1.7z" },
        ["check"] = new[] { "M9.4 17.2 3.9 11.7l2-2 3.5 3.5 8.7-8.7 2 2z" },
        ["clipboard"] = new[] { "M10 1h4v3h-4z M6 4h12a1 1 0 0 1 1 1v15a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z M8.5 9h7v1.6h-7z M8.5 13h7v1.6h-7z" },
        ["fire"] = new[] { "M12 2c0 3 4.5 4.6 4.5 9.4A4.5 4.5 0 0 1 12 16a4.5 4.5 0 0 1-4.5-4.6C7.5 9.8 9 9 9.6 7.6c.6 1.3 1.6 1.8 2.1 1.8C11.4 7.4 12 4.6 12 2z M12 15.6a4 4 0 0 0-4 4.4h8a4 4 0 0 0-4-4.4z" },
        ["timer"] = new[] { "M10 1h4v2h-4z M12 5.4a8.3 8.3 0 1 1 0 16.6 8.3 8.3 0 0 1 0-16.6z M11.2 9h1.6v5.1h-1.6z M12 13.5h4.4v1.6H12z" },
        ["hourglass"] = new[] { "M6 3h12v3.2L13.8 12 18 17.8V21H6v-3.2L10.2 12 6 6.2z" },
        ["calendar"] = new[] { "M4 6h16v15H4z M7 2h2v5H7z M15 2h2v5h-2z M7 11h3.4v3.4H7z M13.6 11H17v3.4h-3.4z M7 16h3.4v3.4H7z M13.6 16H17v3.4h-3.4z" },
        ["monitor"] = new[] { "M3 4h18v12H3z M2 18h20v2.4H2z" },
        ["stats"] = new[] { "M4.5 19.5h3.4V9H4.5z M10.3 19.5h3.4V4.5h-3.4z M16.1 19.5h3.4v-7h-3.4z" },
        ["trend"] = new[] { "M3 17.4 9 11.4l4 4 7-7.8V17h1.6V4.6h-6.1V6.2h3.4l-6.1 6.8-4-4-7.1 7.1z" },
        ["traffic"] = new[] { "M8 2h8a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z M12 5.4a2 2 0 1 0 0 4 2 2 0 0 0 0-4z M12 10.4a2 2 0 1 0 0 4 2 2 0 0 0 0-4z M12 15.4a2 2 0 1 0 0 4 2 2 0 0 0 0-4z" },
        ["friends"] = new[] { "M7 6a3 3 0 1 1 0 6 3 3 0 0 1 0-6z M17 6a3 3 0 1 1 0 6 3 3 0 0 1 0-6z M3 20c0-3.3 1.8-5 4-5s4 1.7 4 5z M13 20c0-3.3 1.8-5 4-5s4 1.7 4 5z" },
        ["search"] = new[] { "M10.5 3a7.5 7.5 0 1 1 0 15 7.5 7.5 0 0 1 0-15z M10.5 5.7a4.8 4.8 0 1 0 0 9.6 4.8 4.8 0 0 0 0-9.6z M16.2 16.2l4.8 4.8-2.1 2.1-4.8-4.8z" },
        ["package"] = new[] { "M12 2l9 5v10l-9 5-9-5V7z M9 9.4h6v4.6H9z" },
        // ---- 对话框按钮前缀 / 其它存量图标位（后续批次复用）----
        ["globe"] = new[] { "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20z M12 2.6a13.4 9 0 0 0 0 18.8 13.4 9 0 0 0 0-18.8z M2.6 11.2h18.8v1.6H2.6z" },
        ["rocket"] = new[] { "M12 2c3.4 1.6 5.8 5.6 5.8 10L15.4 15.6H8.6L6.2 12C6.2 7.6 8.6 3.6 12 2z M9.4 15.6h5.2l-1.6 6.4h-2z M12 6.6a2.2 2.2 0 1 1 0 4.4 2.2 2.2 0 0 1 0-4.4z" },
        ["keyboard"] = new[] { "M2 6h20v12H2z M4 9h2v2H4z M8 9h2v2H8z M12 9h2v2h-2z M16 9h2v2h-2z M4 13h2v2H4z M8 13h8v2H8z M18 13h2v2h-2z" },
        ["paste"] = new[] { "M10 1h4v3h-4z M6 4h12a1 1 0 0 1 1 1v15a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z M8.5 9h6v5h-6z" },
        ["robot"] = new[] { "M11.2 2h1.6v5h-1.6z M2 11h3v5H2z M19 11h3v5h-3z M5 7h14v12H5z M8 10.5h2.5v3H8z M13.5 10.5H16v3h-2.5z" },
        ["paperclip"] = new[] { "M16.4 7.6v8.2a4.4 4.4 0 0 1-8.8 0V6.2a3 3 0 0 1 6 0v9.4a1.5 1.5 0 0 1-3 0V7.6h1.5v7.8a.2.2 0 0 0 .4 0V6.4a1.5 1.5 0 0 0-3 0v9.4a2.9 2.9 0 0 0 5.8 0V7.6z" },
        ["edit"] = new[] { "M3 17.6 14.6 6 18 9.4 6.4 21H3z M15.6 5l2-2 3.4 3.4-2 2z" },
        ["book"] = new[] { "M4 4h7v17H4z M13 4h7v17h-7z" },
        ["trendDown"] = new[] { "M3 6.6 9 12.6l4-4 7 7.8V6.6h1.6v12.4h-6.1V17.4h3.4l-6.1-6.8-4 4z" },
        ["target"] = new[] { "M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20z M12 5.6a6.4 6.4 0 1 0 0 12.8 6.4 6.4 0 0 0 0-12.8z M12 9.2a2.8 2.8 0 1 1 0 5.6 2.8 2.8 0 0 1 0-5.6z" },
        ["image"] = new[] { "M3 5h18v14H3z M6 9.5a1.8 1.8 0 1 1 0 3.6 1.8 1.8 0 0 1 0-3.6z M5 17.2l5-5 3.5 3.5L16 13l3 3.2v1z" },
        ["person"] = new[] { "M12 4a4 4 0 1 1 0 8 4 4 0 0 1 0-8z M4.5 20c0-4 3.4-6.6 7.5-6.6s7.5 2.6 7.5 6.6z" },
        ["chat"] = new[] { "M3 4h18v12H10l-4.5 4.5V16H3z" },
        ["clock"] = new[] { "M12 3a9 9 0 1 1 0 18 9 9 0 0 1 0-18z M11.2 7h1.6v5.4h-1.6z M12 12.6h4.4v1.6H12z" },
        ["puzzle"] = new[] { "M5 5h5v3h4V5h5v5h-3v4h3v5h-5v-3h-4v3H5v-5h3v-4H5z" },
        // ---- 便签悬浮窗顶栏 / 富文本工具条（issue #356）----
        ["bold"] = new[] { "M7 3h6.8a4.6 4.6 0 0 1 2.4 8.5 4.9 4.9 0 0 1-2.9 9.5H7z M10.4 6.2v3.9h3.1a1.95 1.95 0 0 0 0-3.9z M10.4 13.1v4.3h3.4a2.15 2.15 0 0 0 0-4.3z" },
        ["pin"] = new[] { "M8 3h8l-1.5 7h-5z M11 10h2v4l-1 7-1-7z" },
        ["tools"] = new[] { "M14.7 6.3a4.6 4.6 0 1 0-6.4 6.4L3 18l3 3 5.3-5.3a4.6 4.6 0 1 0 6.4-6.4l-2.9 2.9-2.5-.7-.7-2.5z" },
        ["triangleRight"] = new[] { "M8 5l10 7-10 7z" },
        ["todo"] = new[] { "M9.2 16.4L4.8 12l-1.7 1.7 6.1 6.1L20.9 8.1l-1.7-1.7z" },   // 待办项（对勾）
        ["maximize"] = new[] { "M4 4h16v16H4z M6 6h12v12H6z" },
        ["restore"] = new[] { "M9 9h11v11H9z M11 11h7v7h-7z M4 4h14v3.4H7.4V15H4z" },
        ["triangleDown"] = new[] { "M5 8l7 10 7-10z" },
        ["triangleUp"] = new[] { "M5 16l7-10 7 10z" },
    };

    /// <summary>未知语义名的回退：中性圆角块（宁可显示"占位"也不留空白，见 ADR-0012 的 P6）。</summary>
    private static readonly string Fallback = "M5 5h14v14H5z M8 8h8v8H8z";

    /// <summary>
    /// 图标元素（未知名字 → 中性回退）。<paramref name="size"/> 是外框像素；<paramref name="brush"/>
    /// 是语义色名（默认正文色，随皮肤）。
    /// </summary>
    public static Path Create(string name, double size = 20, string brush = "text.main")
    {
        var ds = Paths.TryGetValue(name, out var hit) ? hit : new[] { Fallback };
        var group = new GeometryGroup();
        foreach (var d in ds) group.Children.Add(Geometry.Parse(d));
        group.Freeze();
        var path = new Path
        {
            Data = group,
            Stretch = Stretch.Uniform,   // 24×24 viewBox 缩到目标尺寸
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
        };
        UiTokens.SetBrush(path, Shape.FillProperty, brush);
        return path;
    }

    /// <summary>语义名是否有专属图形（回退块不算）—— 供测试与后续批次核对覆盖面。</summary>
    public static bool Has(string name) => Paths.ContainsKey(name);

    /// <summary>已登记的语义名（供测试钉住覆盖面，避免改名后静默回退到方块）。</summary>
    public static IReadOnlyCollection<string> Names => Paths.Keys;

    /// <summary>随包位图图标目录（<c>{BaseDirectory}/resources/ui/icons</c>，.ico 多尺寸）。</summary>
    private static string IconsDir => System.IO.Path.Combine(AppContext.BaseDirectory, "resources", "ui", "icons");

    /// <summary>位图图标缓存（语义名 → 最大帧；缺失/失败记 null 避免重复探测）。</summary>
    private static readonly Dictionary<string, ImageSource?> BitmapCache = new();

    /// <summary>读取随包 <c>{name}.ico</c> 的最大尺寸帧（缓存）；文件缺失或解码失败返回 null。</summary>
    private static ImageSource? LoadBitmapIcon(string name)
    {
        if (BitmapCache.TryGetValue(name, out var cached)) return cached;
        ImageSource? source = null;
        var file = System.IO.Path.Combine(IconsDir, name + ".ico");
        if (System.IO.File.Exists(file))
        {
            try
            {
                var decoder = new IconBitmapDecoder(new Uri(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                source = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            }
            catch (Exception)
            {
                // 静默: 位图图标解码失败时回退矢量图形，不阻断界面渲染
                source = null;
            }
        }
        BitmapCache[name] = source;
        return source;
    }

    /// <summary>
    /// 位图图标元素（<c>resources/ui/icons/{name}.ico</c>，如 file/folder/folder-cloud/image/media/text）。
    /// 资源缺失返回 null，由调用方回退 <see cref="Create"/> 的矢量图形。
    /// </summary>
    public static Image? TryCreateImage(string name, double size)
    {
        var source = LoadBitmapIcon(name);
        if (source == null) return null;
        var image = new Image
        {
            Source = source,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }
}
