using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using SideDesk.UI.Yaml;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件 UI 主题契约（issue #362 / ADR-0030）：DLL 插件取主题视觉值的**唯一入口**。
///
/// <para><b>词汇表即注册表</b>：token 语义名逐字取自随包的 <c>resources/ui/tokens.v1.json</c>
/// （brush / font / radius / style 四段），本类经 <see cref="UiCardHost.Registries"/> 运行时读表映射，
/// 代码里不复述任何资源键字面量 —— 与渲染器/CI 门禁共用同一份判据（ADR-0017 §2 的形态）。</para>
///
/// <para><b>实时跟随优先</b>：<see cref="Bind"/> 内部走 <c>SetResourceReference</c>，
/// 插件 UI 寄宿在宿主视觉树（ModuleControl）内，资源解析沿视觉树上溯到 Application 级，
/// 换肤时无需插件做任何事即自动刷新。只有非依赖属性场景（自绘、DrawingContext）才用
/// <see cref="GetBrush"/> 快照口径，且应配合 <see cref="PluginHostInfo.Changed"/> 重取。</para>
///
/// <para>HTML 插件侧的对等契约是宿主注入的 <c>--sd-*</c> CSS 变量（docs/html-plugin-spec.md §7）。</para>
/// </summary>
public static class PluginTheme
{
    /// <summary>
    /// 把依赖属性绑定到语义 token，动态引用、随换肤实时生效。
    /// token 形如 <c>bg.input</c>（缺省 brush 段，constant 段自动回落）或显式带段前缀
    /// <c>radius:card</c> / <c>font:body</c>（绑定 CornerRadius / FontSize 等非画刷属性时用）。
    /// 未知 token 静默跳过（不抛、不设值），插件可据此兼容旧版宿主。
    /// </summary>
    public static void Bind(FrameworkElement el, DependencyProperty prop, string token)
    {
        var (kind, name) = SplitToken(token, "brush");
        var key = Key(kind, name);
        if (key != null) el.SetResourceReference(prop, key);
    }

    /// <summary>
    /// 快照取 brush token 当前值（自绘等非 DP 场景用）。**不随换肤刷新** ——
    /// 长期持有的画刷请改用 <see cref="Bind"/>，或订阅 <see cref="PluginHostInfo.Changed"/> 重取。
    /// </summary>
    public static Brush? GetBrush(string brushToken)
    {
        var key = Key("brush", brushToken);
        return key == null ? null : Application.Current?.TryFindResource(key) as Brush;
    }

    /// <summary>font 语义 token（<c>tiny</c> / <c>smallPlus</c> / <c>body</c> …）→ 当前字号；未知 token 回落 <paramref name="fallback"/></summary>
    public static double FontSize(string fontToken, double fallback = 11)
    {
        var key = Key("font", fontToken);
        var v = key == null ? null : Application.Current?.TryFindResource(key);
        return v is double d ? d : fallback;
    }

    /// <summary>radius 语义 token（<c>small</c> / <c>card</c> / <c>large</c> / <c>xlarge</c>）→ 当前圆角；未知 token 回落 <paramref name="fallback"/></summary>
    public static CornerRadius Radius(string radiusToken, double fallback = 6)
    {
        var key = Key("radius", radiusToken);
        var v = key == null ? null : Application.Current?.TryFindResource(key);
        return v is CornerRadius cr ? cr : new CornerRadius(fallback);
    }

    /// <summary>style 语义 token（<c>button.primary</c> / <c>textBox.global</c> …）→ 宿主样式资源；未知 token 返回 null（插件应回落自带样式）</summary>
    public static Style? Style(string styleToken)
    {
        var key = Key("style", styleToken);
        return key == null ? null : Application.Current?.TryFindResource(key) as Style;
    }

    /// <summary>列出某段的全部合法 token 名（<c>brush</c> / <c>color</c> / <c>font</c> / <c>radius</c> / <c>style</c>）——文档生成与调试用</summary>
    public static IReadOnlyCollection<string> Tokens(string kind) => UiCardHost.Registries.TokensOf(kind);

    private static string? Key(string kind, string token) => UiCardHost.Registries.ResourceKey(kind, token);

    /// <summary>拆「段前缀:语义名」（如 <c>radius:card</c>）；无前缀时用 <paramref name="defaultKind"/></summary>
    private static (string Kind, string Name) SplitToken(string token, string defaultKind)
    {
        var i = token.IndexOf(':');
        return i > 0 ? (token[..i], token[(i + 1)..]) : (defaultKind, token);
    }
}
