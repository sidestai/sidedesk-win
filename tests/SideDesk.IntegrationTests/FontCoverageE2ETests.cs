using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 字形覆盖 E2E（#692/#693 同族的字体问题回归）：断言应用会用到的**主题字体族**
/// 真能渲染**界面字形清单**（中文 + 图标字形）。
///
/// <para><b>为什么必须有它</b>：字体缺口的表现是「有的行有的不行」——同一字体解析失败后
/// 逐字形兜底，哪行正常取决于那行字符恰好被兜住，因此极易被当成偶发。2026-10-15/16 真机
/// 豆腐（下拉菜单整片方块）正是如此：dwrite 只认注册表登记的字体，主题 <c>FontFamilyMain</c>
/// 取「Microsoft YaHei UI」而该族未登记 → 逐字形兜底 → 行际差异。</para>
///
/// <para><b>判据取 WPF 路径而非 GDI</b>：GDI 走 fontconfig 有字形级兜底，会把问题藏起来
/// （当初「GDI 探针全好、WPF 全豆腐」的分裂即此）。</para>
///
/// <para><b>两档判据</b>：严格档（<c>RequiresWindows</c>）要求主题字体族**自身**可解析且全覆盖
/// ——需要完整 Windows 字体集（Microsoft YaHei UI / SimSun 等系统字体），Wine 下这些族名不会
/// 自动进注册表（见 #692），故挡出 Wine 档；环境无关档只对**能解析**的族提覆盖要求，
/// 钉住已登记字体不再退回成无 CJK 的拉丁字体（本次豆腐的直接成因）。</para>
/// </summary>
[Trait("Category", "Integration")]
public class FontCoverageE2ETests
{
    /// <summary>界面字形清单：产品按钮/标题栏实际在用的图标字形 + 中文样例。</summary>
    private const string Symbols = "▾▼▶✕⋯✓";

    private const string CjkSample = "中文测试你好";

    /// <summary>主题字体族（resources/themes/*.json 的 font.family 实际取值面）+ 常见回落族。</summary>
    public static TheoryData<string> ThemeFontFamilies() => new()
    {
        "Microsoft YaHei UI",
        "Segoe UI, Microsoft YaHei UI",
        "Microsoft YaHei",
        "Segoe UI",
        "Arial",
        "Tahoma",
        "SimSun",
        "SimHei",
    };

    /// <summary>
    /// 严格档：主题字体族**自身**必须可解析且全覆盖。要求完整 Windows 字体集——
    /// Wine 下系统字体族名不进 dwrite 注册表（#692），属环境缺口，挡出 Wine 档。
    /// </summary>
    [Theory]
    [Trait("Category", "RequiresWindows")]
    [MemberData(nameof(ThemeFontFamilies))]
    public void 主题字体族应自身覆盖界面字形(string family)
    {
        var typeface = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var gt),
            $"字体族 '{family}' 解析不出 GlyphTypeface——该环境下文字只能靠兜底，下拉/正文会间歇性豆腐");

        AssertNoMissingGlyphs(gt, family);
    }

    /// <summary>
    /// 环境无关档：**能解析**的字体族必须全覆盖。钉住「已登记字体族」不再退回成
    /// 无 CJK 的拉丁字体——2026-10-16 的豆腐直接成因就是登记指向了拉丁备份字体。
    /// 解析不到的族不在本条判据面（走兜底，见严格档）。
    /// </summary>
    [Theory]
    [MemberData(nameof(ThemeFontFamilies))]
    public void 可解析的字体族应覆盖界面字形(string family)
    {
        var typeface = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (!typeface.TryGetGlyphTypeface(out var gt)) return;   // 未登记族：兜底渲染，严格档管

        AssertNoMissingGlyphs(gt, family);
    }

    private static void AssertNoMissingGlyphs(GlyphTypeface gt, string family)
    {
        var map = gt.CharacterToGlyphMap;
        var missing = (Symbols + CjkSample)
            .Distinct()
            .Where(c => !map.ContainsKey(c))
            .Select(c => $"{c}(U+{(int)c:X4})")
            .ToArray();

        Assert.True(missing.Length == 0,
            $"'{family}' 缺 {missing.Length} 个界面字形：{string.Join(" ", missing)}——真实界面会显示为方块（#692/#693 同族）。" +
            " 定位与修法：族能解析却缺字形 = dwrite 注册表（HKLM ...\\Fonts）指向了**无 CJK 的拉丁原件**，" +
            "不是字体坏了。Wine 下同名前缀文件（drive_c/windows/Fonts/*.ttf）与注册表是两套，只换其一会被另一套顶掉；" +
            "两者都要指向含 CJK 的合并字体。一键换血：" +
            "python3 tools/tests/wine-cjk-fonts.py --merged <合并字体.ttf> <WINE前缀>...（脚本会把内部族名改写成目标族，避免同族冲突）。" +
            " 装完后按 Ctrl+F5 触发本条回归；持续修复见 #692。");
    }
}
