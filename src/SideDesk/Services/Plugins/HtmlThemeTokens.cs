using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using SideDesk.UI.Yaml;

namespace SideDesk.Services.Plugins;

/// <summary>
/// HTML 插件主题变量注入（issue #364 / ADR-0030 第二通道）：把随包 <c>tokens.v1.json</c> 的
/// 语义 token 解析成当前主题下的 CSS 变量值表（<c>--sd-*</c>），供 <see cref="HtmlPluginHost"/>
/// 在文档创建时注入、换肤时随 themeChanged 事件全量下发。
///
/// <para><b>命名</b>：语义名的 <c>.</c> 换成 <c>-</c> 加 <c>--sd-</c> 前缀（<c>text.muted</c> →
/// <c>--sd-text-muted</c>）。brush 段与 color 段同名时 brush 优先（取画刷的颜色值）。</para>
///
/// <para><b>取值口径</b>：brush/color → CSS 颜色（不透明 #RRGGBB，半透明 rgba()）；
/// font → px 字号；radius → px 圆角（取四角一致的 TopLeft）。style 段是 WPF Style，
/// 无 CSS 对应物，不导出。</para>
///
/// <para>internal：纯内部实现，插件面对的契约是 CSS 变量本身，不是本类。</para>
/// </summary>
internal static class HtmlThemeTokens
{
    private const string Prefix = "--sd-";

    /// <summary>构建当前主题下的完整变量表（变量名 → CSS 值）。无 Application（单测）时返回空表。</summary>
    public static IReadOnlyDictionary<string, string> BuildMap()
    {
        var app = Application.Current;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (app == null) return map;

        var reg = UiCardHost.Registries;
        // 同名冲突优先级：brush > constant > color（brush 最后写，覆盖前者；与 ResourceKey 的 constant 回落语义一致）
        foreach (var name in reg.TokensOf("color")) AddIfResolved(map, name, ResolveColor(app, reg.ResourceKey("color", name)));
        foreach (var name in reg.TokensOf("constant")) AddIfResolved(map, name, ResolveColor(app, reg.ResourceKey("constant", name)));
        foreach (var name in reg.TokensOf("brush")) AddIfResolved(map, name, ResolveColor(app, reg.ResourceKey("brush", name)));
        foreach (var name in reg.TokensOf("font")) AddIfResolved(map, name, ResolvePx(app, reg.ResourceKey("font", name)));
        foreach (var name in reg.TokensOf("radius")) AddIfResolved(map, name, ResolveRadius(app, reg.ResourceKey("radius", name)));
        return map;
    }

    /// <summary>语义名 → CSS 变量名（<c>text.muted</c> → <c>--sd-text-muted</c>）</summary>
    public static string VarName(string semantic) => Prefix + semantic.Replace('.', '-');

    private static void AddIfResolved(Dictionary<string, string> map, string semantic, string? cssValue)
    {
        if (cssValue != null) map[VarName(semantic)] = cssValue;
    }

    private static string? ResolveColor(Application app, string? key)
    {
        if (key == null) return null;
        var v = app.TryFindResource(key);
        var color = v switch
        {
            SolidColorBrush b => b.Color,
            Color c => c,
            _ => (Color?)null,
        };
        return color == null ? null : ToCssColor(color.Value);
    }

    /// <summary>WPF 颜色 → CSS 颜色：不透明 #RRGGBB，半透明 rgba(r,g,b,a)（alpha 保留 3 位小数）</summary>
    internal static string ToCssColor(Color c) =>
        c.A == 255
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            : string.Create(CultureInfo.InvariantCulture, $"rgba({c.R},{c.G},{c.B},{Math.Round(c.A / 255.0, 3)})");

    private static string? ResolvePx(Application app, string? key)
    {
        if (key == null) return null;
        return app.TryFindResource(key) is double d
            ? string.Create(CultureInfo.InvariantCulture, $"{d}px")
            : null;
    }

    private static string? ResolveRadius(Application app, string? key)
    {
        if (key == null) return null;
        return app.TryFindResource(key) is CornerRadius cr
            ? string.Create(CultureInfo.InvariantCulture, $"{cr.TopLeft}px")
            : null;
    }
}
