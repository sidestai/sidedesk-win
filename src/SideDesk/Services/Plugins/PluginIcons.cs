using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.IO;
using WpfPath = System.Windows.Shapes.Path;
using IoPath = System.IO.Path;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件 manifest icon 字段的解析与渲染（issue #200）：把 <see cref="PluginConfig.Icon"/>
/// 从「一律按文本渲染」升级为三种形态——
/// 1) <b>SvgFile</b>：指向插件目录内的 .svg 相对路径 → 解析为矢量图形，随主题填色（红线 #10 推荐形态）；
/// 2) <b>Text</b>：其余非空值（存量插件的 emoji）→ 调用方继续按文本拼接渲染，行为不变；
/// 3) <b>Default</b>：空值或 SVG 文件缺失 → 宿主内置矢量拼图图形，绝不显示路径文字。
///
/// <para>解析与渲染分离：分类是纯逻辑（供单测），视觉工厂只在 UI 线程调用。
/// SVG 支持最小图元集 path/circle/rect（图标类 SVG 的全覆盖），复杂 SVG 不支持的图元直接跳过。</para>
/// </summary>
internal static class PluginIcons
{
    internal enum IconKind { Default, Text, SvgFile }

    /// <summary>icon 分类结果：Kind=Text 时 Text 非空；Kind=SvgFile 时 SvgPath 非空。</summary>
    internal sealed record ResolvedIcon(IconKind Kind, string Text, string? SvgPath)
    {
        public static ResolvedIcon OfDefault() => new(IconKind.Default, "", null);
        public static ResolvedIcon OfText(string text) => new(IconKind.Text, text, null);
        public static ResolvedIcon OfSvg(string path) => new(IconKind.SvgFile, "", path);
    }

    /// <summary>
    /// 分类 manifest 的 icon 值（纯逻辑）。SVG 只认 .svg 扩展名且文件必须存在于插件目录，
    /// 缺失/非法一律回退 Default（不显示路径文字）；.png 等位图路径本期不支持——像路径的值绝不进
    /// Text 形态（否则把路径当文字显示），一律回退 Default；其余非空值按存量 emoji 文本处理。
    /// </summary>
    internal static ResolvedIcon Resolve(string? iconValue, string? pluginDirectory)
    {
        var value = iconValue?.Trim();
        if (string.IsNullOrEmpty(value)) return ResolvedIcon.OfDefault();
        if (value.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return ResolveSvg(value, pluginDirectory);
        // 位图扩展名（含错误的 .svg 拼写变体之外）也按「路径」对待：不支持就回退，不显示路径文字
        if (ImagePathSuffixes.Contains(IoPath.GetExtension(value), StringComparer.OrdinalIgnoreCase))
            return ResolvedIcon.OfDefault();
        return ResolvedIcon.OfText(value);
    }

    private static ResolvedIcon ResolveSvg(string value, string? pluginDirectory)
    {
        if (string.IsNullOrEmpty(pluginDirectory)) return ResolvedIcon.OfDefault();
        try
        {
            var fullPath = IoPath.GetFullPath(IoPath.Combine(pluginDirectory, value));
            var dirFull = IoPath.GetFullPath(pluginDirectory);
            // 路径越界防护（同 HtmlPluginHost 文档自服务的判据）
            if (!fullPath.StartsWith(dirFull + IoPath.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return ResolvedIcon.OfDefault();
            return File.Exists(fullPath) ? ResolvedIcon.OfSvg(fullPath) : ResolvedIcon.OfDefault();
        }
        catch
        {
            return ResolvedIcon.OfDefault();
        }
    }

    private static readonly HashSet<string> ImagePathSuffixes = new(StringComparer.OrdinalIgnoreCase)
    { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico" };

    /// <summary>
    /// 字符串标题槽位的展示文案（菜单 Header / 面板标题 / 组件标题）：
    /// SVG 与缺省形态只显示插件名（图标走独立视觉槽位或省略）；存量 emoji 维持原拼接，零回归。
    /// </summary>
    internal static string Title(PluginConfig config) =>
        Resolve(config.Icon, config.SourceDirectory) is { Kind: IconKind.Text, Text: var t }
            ? $"{t} {config.DisplayName}"
            : config.DisplayName;

    /// <summary>
    /// MenuItem.Icon 等视觉槽位的矢量图形：SVG/缺省形态返回随主题填色的 Path，存量 emoji 返回
    /// null（调用方维持原文本渲染）。缺省图形为内置矢量拼图（对齐 BrandIcons 的自绘近似先例）。
    /// </summary>
    internal static WpfPath? CreateMenuVisual(PluginConfig config, double size = 16)
    {
        var resolved = Resolve(config.Icon, config.SourceDirectory);
        GeometryGroup? group = resolved.Kind switch
        {
            IconKind.SvgFile => ParseSvg(resolved.SvgPath!),
            IconKind.Default => ParsePuzzleDefault(),
            _ => null,
        };
        if (group == null) return null;

        var path = new WpfPath
        {
            Data = group,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        // 与 BrandIcons 同款主题接线：正文色随主题换色
        path.SetResourceReference(Shape.FillProperty, "BrushTextMain");
        return path;
    }

    /// <summary>
    /// 最小 SVG 提取器：path 的 d 属性 + circle/rect 三个图元，合并为一个 GeometryGroup。
    /// 文件读取失败或没有可识别图元返回 null（调用方回退缺省图形）。命名空间前缀（&lt;svg:path&gt;）兼容。
    /// </summary>
    internal static GeometryGroup? ParseSvg(string svgFile)
    {
        try
        {
            var svg = File.ReadAllText(svgFile);
            var group = new GeometryGroup();

            foreach (Match m in PathRegex.Matches(svg))
                group.Children.Add(Geometry.Parse(m.Groups["d"].Value));

            foreach (Match m in CircleRegex.Matches(svg))
            {
                if (!Num(m, "cx", out var cx) || !Num(m, "cy", out var cy) || !Num(m, "r", out var r)) continue;
                group.Children.Add(new EllipseGeometry(new Point(cx, cy), r, r));
            }

            foreach (Match m in RectRegex.Matches(svg))
            {
                if (!Num(m, "x", out var x) || !Num(m, "y", out var y)
                    || !Num(m, "width", out var w) || !Num(m, "height", out var h)) continue;
                group.Children.Add(new RectangleGeometry(new Rect(x, y, w, h)));
            }

            if (group.Children.Count == 0) return null;
            group.Freeze();
            return group;
        }
        catch
        {
            return null;
        }
    }

    private static readonly Regex PathRegex =
        new(@"<(?:[a-zA-Z0-9]+:)?path\b[^>]*?\bd\s*=\s*[""'](?<d>[^""']+)[""']", RegexOptions.Compiled);
    private static readonly Regex CircleRegex =
        new(@"<(?:[a-zA-Z0-9]+:)?circle\b[^>]*?\bcx\s*=\s*[""'](?<cx>[^""']+)[""'][^>]*?\bcy\s*=\s*[""'](?<cy>[^""']+)[""'][^>]*?\br\s*=\s*[""'](?<r>[^""']+)[""']", RegexOptions.Compiled);
    private static readonly Regex RectRegex =
        new(@"<(?:[a-zA-Z0-9]+:)?rect\b[^>]*?\bx\s*=\s*[""'](?<x>[^""']+)[""'][^>]*?\by\s*=\s*[""'](?<y>[^""']+)[""'][^>]*?\bwidth\s*=\s*[""'](?<width>[^""']+)[""'][^>]*?\bheight\s*=\s*[""'](?<height>[^""']+)[""']", RegexOptions.Compiled);

    /// <summary>正则组值转 double（invariant；非法或科学计数法之外的怪值跳过该图元）。</summary>
    private static bool Num(Match m, string group, out double value) =>
        double.TryParse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// 缺省图形：24×24 矢量拼图（MDI puzzle，Apache 2.0 / Pictogrammers Free License，来源注释在案）。
    /// </summary>
    private static GeometryGroup? ParsePuzzleDefault()
    {
        try
        {
            var group = new GeometryGroup();
            group.Children.Add(Geometry.Parse(
                "M20.5,11H19V7C19,5.89 18.1,5 17,5H13V3.5A2.5,2.5 0 0,0 10.5,1A2.5,2.5 0 0,0 8,3.5V5H4A2,2 0 0,0 2,7V10.8H3.5C5,10.8 6.2,12 6.2,13.5C6.2,15 5,16.2 3.5,16.2H2V20A2,2 0 0,0 4,22H7.8V20.5C7.8,19 9,17.8 10.5,17.8C12,17.8 13.2,19 13.2,20.5V22H17A2,2 0 0,0 19,20V16H20.5A2.5,2.5 0 0,0 23,13.5A2.5,2.5 0 0,0 20.5,11Z"));
            group.Freeze();
            return group;
        }
        catch
        {
            return null;
        }
    }
}
