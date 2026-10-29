using System;
using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// 宿主自绘节点的**语义 token 取用点**（internal：不属公有 API，故不进 registry.json 的 uiTypes）。
///
/// <para><b>为什么收拢</b>：自绘节点要自己建控件，用不上渲染器的 <c>ApplyBrush</c>/<c>ApplyFontSize</c>，
/// 于是每个节点都写过一份"语义名 → 资源键 → 查 Application 资源"的私有 helper。到第 5 个自绘节点
/// （剪贴板历史）时已是第五份复制 —— 收敛到这里，节点只表达语义名。</para>
///
/// <para><b>两条纪律</b>（沿自各节点的既有注释）：① 键经 <c>tokens.v1.json</c> 取，**不出现键字面量**，
/// 于是新文件的主题耦合额度保持 0；② 查不到时**回落默认值**而不是不设 —— 不设就等于靠继承，
/// 宿主底色一变即破相（ADR-0012 的 P6）。</para>
/// </summary>
internal static class UiTokens
{
    /// <summary>字号语义名（<c>tiny</c>/<c>small</c>/<c>smallPlus</c>/…）→ 缩放后的实际值；查不到回落 <paramref name="fallback"/></summary>
    public static double Font(string semantic, double fallback = 11)
    {
        var key = UiCardHost.Registries.ResourceKey("font", semantic);
        var v = key == null ? null : System.Windows.Application.Current?.TryFindResource(key);
        return v is double d ? d : fallback;
    }

    /// <summary>卡片标题字号：随「卡片内字体大小」设置（基准 12 大 1 号），与 <c>ModuleControl</c> 卡片标题同口径（#853）</summary>
    public static double CardTitleFont() => Framework.AppSettings.Instance.FS(13);

    /// <summary>语义色（<c>text.main</c>/<c>text.muted</c>/…）→ 资源引用（动态引用，随换肤生效）</summary>
    public static void SetBrush(FrameworkElement el, DependencyProperty prop, string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", semantic);
        if (key != null) el.SetResourceReference(prop, key);
    }

    /// <summary>
    /// 同上，但给**富文本元素**用（<see cref="System.Windows.Documents.TextElement"/>：Paragraph / Run / Span）。
    /// 它们不是 <see cref="FrameworkElement"/> 而是 <c>FrameworkContentElement</c>——两套基类各有一条
    /// <c>SetResourceReference</c>，所以这里得单独重载一次（代码块 / ANSI / Diff 三个节点都靠它上色）。
    /// </summary>
    public static void SetBrush(System.Windows.FrameworkContentElement el, DependencyProperty prop, string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", semantic);
        if (key != null) el.SetResourceReference(prop, key);
    }

    /// <summary>样式语义名（<c>button.standard</c>/<c>button.primary</c>/<c>textBox.global</c>）→ Style 资源</summary>
    public static Style? Style(string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("style", semantic);
        return key == null ? null : System.Windows.Application.Current?.TryFindResource(key) as Style;
    }
}
