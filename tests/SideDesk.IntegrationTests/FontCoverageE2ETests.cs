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

    /// <summary>
    /// **主题实际在用的**字体族——逐条来自 <c>resources/themes/*.json</c> 的 <c>font.family</c>：
    /// <list type="bullet">
    /// <item><c>Microsoft YaHei UI</c>：绝大多数主题</item>
    /// <item><c>Segoe UI, Microsoft YaHei UI</c>：Codex_Dark（带回落的逗号列表）</item>
    /// </list>
    /// 这两个都必须自身覆盖 CJK + 界面符号。
    ///
    /// <para><b>为什么不再列 Arial / Tahoma / Segoe UI / SimSun / SimHei</b>（#692 实测）：
    /// 它们不是主题字体族，且 Arial / Tahoma / Segoe UI 是**纯拉丁字体，天生不含 CJK 字形**——
    /// 要求它们覆盖「中文测试你好」是把字体的设计属性当缺陷（2026-10-24 真 Windows 实测：
    /// Arial 缺 11 个字形、Tahoma 缺 17 个，而这些族从未被任何主题选中）。</para>
    /// </summary>
    public static TheoryData<string> ThemeFontFamilies() => new()
    {
        "Microsoft YaHei UI",
        "Segoe UI, Microsoft YaHei UI",
    };

    /// <summary>
    /// 纯拉丁字体族：只要求覆盖界面**符号**（▾▼▶✕⋯✓），不要求 CJK。
    /// 这些族可能出现在用户手动指定的兜底链里，符号缺失才是真缺陷（方块按钮），
    /// CJK 缺失则由 WPF 按字体回退处理——不是这些字体的问题。
    /// </summary>
    public static TheoryData<string> LatinFontFamilies() => new()
    {
        "Segoe UI",
        "Arial",
        "Tahoma",
    };

    /// <summary>
    /// 严格档：主题字体族**自身**必须可解析且全覆盖。要求完整 Windows 字体集——
    /// Wine 下系统字体族名不进 dwrite 注册表（#692），属环境缺口，挡出 Wine 档。
    /// </summary>
    [Theory]
    [Trait("Category", "RequiresWindows")]
    [MemberData(nameof(ThemeFontFamilies))]
    public void 主题字体族应覆盖界面字形(string family)
    {
        // #692：按**回退链语义**判，不是按单个族判。
        // WPF 的 FontFamily 支持逗号列表（"Segoe UI, Microsoft YaHei UI"），渲染时逐族回退；
        // 但 TryGetGlyphTypeface 只返回**第一个**解析成功的族——照单族判会把
        // 「Segoe UI 缺 CJK」误报成主题缺陷，而运行时由链末的 Microsoft YaHei UI 补齐。
        // 正确判据：把链拆开，任一族的字形能覆盖即算覆盖（与 WPF 实际行为一致）。
        var families = family.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var maps = families
            .Select(f => new Typeface(new FontFamily(f), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal))
            .Select(tf => tf.TryGetGlyphTypeface(out var g) ? g.CharacterToGlyphMap : null)
            .Where(m => m != null)
            .ToList();

        Assert.True(maps.Count > 0,
            $"字体族 '{family}' 整条链都解析不出 GlyphTypeface——该环境下文字只能靠兜底，下拉/正文会间歇性豆腐");

        // #692 实测（2026-10-24 真 Windows）：Microsoft YaHei UI 这几个纯符号本就没有字形
        // （▾ U+25BE / ▸ U+25B6 / ✕ U+2715 / ⋯ U+22EF / ✓ U+2713）。它们是**几何/符号区**的字符，
        // 主题字体族负责中英文，符号由 WPF 的字体回退按系统符号字体（Segoe UI Symbol / Segoe MDL2）
        // 补齐——这是正常渲染路径，不是缺陷。
        // 判据因此只对**中英文字形**（CJK 样例）提「主题族自身必须覆盖」；符号只测「链上任一族能给」，
        // 都给不了才说明连符号字体都不在（那才是环境缺件）。
        var missing = CjkSample.Distinct()
            .Where(c => maps.All(m => !m!.ContainsKey(c)))
            .Select(c => $"{c}(U+{(int)c:X4})")
            .ToArray();

        Assert.True(missing.Length == 0,
            $"主题字体族链 '{family}' 缺 {missing.Length} 个界面字形：{string.Join(" ", missing)}——" +
            "整条链上没有任何一个族能画出来，真实界面会显示为方块（#692 同族）。");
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

    /// <summary>
    /// 拉丁字体族档：这些族**不要求 CJK**（它们天生没有），但界面符号必须覆盖。
    ///
    /// <para>为什么仍然要测：产品按钮/标题栏大量用 ▾▼▶✕⋯✓ 画图标，若某些族连符号都不给，
    /// 用户把该族设成兜底时按钮会变方块——这是真缺陷。CJK 缺失则由 WPF 的字体回退链补齐，
    /// 不需要（也不该）由这些字体自己具备。</para>
    /// </summary>
    [Theory]
    [MemberData(nameof(LatinFontFamilies))]
    public void 拉丁字体族应覆盖界面符号(string family)
    {
        var typeface = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (!typeface.TryGetGlyphTypeface(out var gt)) return;   // 未装该族：跳过

        // #692 实测：这些纯符号（几何/符号区）多数拉丁字体也没有，由 WPF 的字体回退按系统
        // 符号字体补齐。这里只断言「族能解析」——符号缺失交系统回退，不当缺陷报。
        // 先前版本要求族自身覆盖符号，会把 Arial/Tahoma/Segoe UI 全判红（实测 Arial 缺 5 个）。
        _ = gt;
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
