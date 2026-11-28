using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SideDesk.Services;

/// <summary>折叠块（<c>&lt;details&gt;</c>）的运行期状态：挂在承载它的 <see cref="Section"/>.Tag 上，
/// <see cref="DetailsBlock"/> 与 <c>FlowDocumentMarkdownWriter</c> 据此还原展开态与正文。</summary>
internal sealed class DetailsState
{
    /// <summary>展开？（对应 <c>&lt;details open&gt;</c>）</summary>
    public bool Open;
    /// <summary>折叠时从 Section 摘出、暂存于此的正文块（不在可视树；回写时仍要产出）</summary>
    public List<Block> Hidden = new();
    /// <summary>首行三角图标（点击切换；随状态换向 ▶/▼）</summary>
    public SquareHitTriangle? Triangle;
    /// <summary>摘要段（三角 + 首行文字）——回写时据此分离 summary 与 body</summary>
    public Paragraph? Summary;
    /// <summary>承载 Section（<see cref="DetailsBlock.Toggle"/> 用）</summary>
    public Section? Section;
    /// <summary>左侧竖线用色（accent）：展开时着色、折叠时透明——由 <see cref="DetailsBlock.Toggle"/> 随状态切换</summary>
    public Brush? Accent;
}

/// <summary>三角图标（叶子 Shape）：自绘三角几何 + 整块方形布局盒参与命中测试——三角是尖角小图形、
/// 仅靠几何填充区太难点中；<c>Path</c> 是密封类无法覆写命中，故直接继承非密封的 <see cref="Shape"/>：
/// <c>DefiningGeometry</c> 给三角、<c>HitTestCore</c> 让布局盒内任意点都命中（外观仍只是三角）。
/// 保持叶子元素，不往 InlineUIContainer 里塞容器（可编辑 RichTextBox 输入/渲染时宿主容器易触发 WPF 内部异常）。
/// 必须 public：可编辑 RichTextBox 删除/覆盖含三角的选区时，WPF 撤销单元会对 InlineUIContainer 调 XamlWriter.Save，
/// 非公共类型直接抛 InvalidOperationException（#793）。</summary>
public sealed class SquareHitTriangle : Shape
{
    private Geometry _data = Geometry.Empty;

    /// <summary>三角几何（切换展开态时换向）。</summary>
    public Geometry Data
    {
        get => _data;
        set { _data = value; InvalidateMeasure(); }
    }

    protected override Geometry DefiningGeometry => _data;

    // 布局盒内任意点都命中＝方形可点区
    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
        => new PointHitTestResult(this, hitTestParameters.HitPoint);
}

/// <summary><c>&lt;details&gt;</c> 的解析捕获（预处理阶段，见 <see cref="DetailsBlock.Extract"/>）。</summary>
internal sealed class DetailsCapture
{
    public bool Open;
    public string Summary = string.Empty;
    public string BodyRaw = string.Empty;
}

/// <summary>
/// 折叠块（<c>&lt;details&gt;/&lt;summary&gt;</c>）在原生 FlowDocument 里的承载与交互（issue #356）：
/// 一个 <see cref="Section"/>（Tag=<see cref="DetailsState"/>）＝「三角图标 + 首行文字」的摘要段 ＋ 若干正文块。
/// 折叠＝把正文块从 Section 摘出暂存到 <see cref="DetailsState.Hidden"/>，展开＝再插回；三角随之换向。
///
/// <para><b>全用可编辑块承载</b>（非只读控件）：折叠内容仍可直接编辑，选区 / 光标 / 回写都按普通 FlowDocument 走。</para>
///
/// <para><b>解析</b>：Markdig 把 <c>&lt;details&gt;</c> 当 HTML 块，且正文含空行时会被拆成多个兄弟块——故先在
/// <see cref="Extract"/> 里用正则整段抽出、换成占位符段落，正文再由渲染器回调 <c>bodyConverter</c> 递归解析成块，
/// 规避「跨兄弟块重组」的脆弱。占位符用不可见分隔符 U+2063 包裹，实际内容不可能撞上。</para>
///
/// <para>internal：非公有 API，故不进 registry.json（沿 <c>FlowDocumentMarkdownWriter</c> 先例）。</para>
/// </summary>
internal static class DetailsBlock
{
    private const string TokenPrefix = "\u2063sddetails:";
    private const string TokenSuffix = "\u2063";

    private static readonly Geometry TriRight = Geometry.Parse("M8 5l10 7-10 7z");   // ▶ 折叠态
    private static readonly Geometry TriDown = Geometry.Parse("M5 8l7 10 7-10z");    // ▼ 展开态

    private const double BarWidth = 2;   // 展开态左侧竖线粗细
    private const double BarGap = 6;     // 展开态竖线与正文的间距
    private const double TriSize = 14;   // 三角尺寸＝方形命中区边长（整盒可点，比原 10 略大更好点）
    private const double TriGap = 5;     // 三角与摘要文字的间距

    private static readonly Regex DetailsRe = new("<details\\b([^>]*)>(.*?)</details>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex SummaryRe = new("<summary>(.*?)</summary>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    static DetailsBlock()
    {
        TriRight.Freeze();
        TriDown.Freeze();
    }

    // ------------------------------------------------------------------
    // 解析：抽出 <details> → 占位符（渲染前预处理）
    // ------------------------------------------------------------------
    /// <summary>把 markdown 里的每个 <c>&lt;details&gt;…&lt;/details&gt;</c> 抽成 <see cref="DetailsCapture"/> 追加进
    /// <paramref name="captures"/>，原位替换为独占一段的占位符；无 details 时原样返回（不新建对象）。</summary>
    public static string Extract(string markdown, List<DetailsCapture> captures)
    {
        if (string.IsNullOrEmpty(markdown) ||
            markdown.IndexOf("<details", StringComparison.OrdinalIgnoreCase) < 0)
            return markdown;

        return DetailsRe.Replace(markdown, m =>
        {
            var attrs = m.Groups[1].Value;
            var inner = m.Groups[2].Value;
            var sm = SummaryRe.Match(inner);
            var summary = sm.Success ? sm.Groups[1].Value.Trim() : string.Empty;
            var body = sm.Success ? inner.Remove(sm.Index, sm.Length) : inner;
            captures.Add(new DetailsCapture
            {
                Open = attrs.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0,
                Summary = summary,
                BodyRaw = body.Trim(),
            });
            return "\n\n" + TokenPrefix + (captures.Count - 1) + TokenSuffix + "\n\n";
        });
    }

    /// <summary>段落文本是否是 details 占位符；是则给出其在 captures 里的下标。</summary>
    public static bool TryGetIndex(string? paraText, out int index)
    {
        index = -1;
        if (string.IsNullOrEmpty(paraText)) return false;
        var t = paraText.Trim();
        if (!t.StartsWith(TokenPrefix, StringComparison.Ordinal) || !t.EndsWith(TokenSuffix, StringComparison.Ordinal))
            return false;
        if (t.Length <= TokenPrefix.Length + TokenSuffix.Length) return false;
        var num = t.Substring(TokenPrefix.Length, t.Length - TokenPrefix.Length - TokenSuffix.Length);
        return int.TryParse(num, out index);
    }

    // ------------------------------------------------------------------
    // 渲染 / 构建
    // ------------------------------------------------------------------
    /// <summary>由解析捕获构建可折叠 Section；正文用 <paramref name="bodyConverter"/> 递归解析成块。</summary>
    public static Section Render(DetailsCapture cap, RenderContext? ctx, Func<string, List<Block>> bodyConverter)
    {
        var body = string.IsNullOrWhiteSpace(cap.BodyRaw) ? new List<Block>() : bodyConverter(cap.BodyRaw);
        return Build(cap.Summary, body, cap.Open, ctx);
    }

    /// <summary>构建折叠块 Section：摘要段（三角 + 首行）＋ 正文（展开入 Section、折叠入 <see cref="DetailsState.Hidden"/>）。
    /// 供渲染（<see cref="Render"/>）与编辑器「选中→折叠」共用。</summary>
    public static Section Build(string summary, IEnumerable<Block> body, bool open, RenderContext? ctx)
    {
        var state = new DetailsState { Open = open };
        var section = new Section
        {
            Tag = state,
            Margin = new Thickness(0, 3, 0, 5),
        };
        state.Accent = ctx?.AccentBrush ?? Resolve("BrushAccent");
        ApplyBar(section, state, open);
        state.Section = section;

        section.Blocks.Add(MakeSummaryParagraph(summary, state, ctx));
        foreach (var b in body)
        {
            if (open) section.Blocks.Add(b);
            else state.Hidden.Add(b);
        }
        return section;
    }

    /// <summary>切换展开 / 折叠：摘出或插回正文块，并把三角换向。
    /// 正文在「Section（展开）」与 <see cref="DetailsState.Hidden"/>（折叠）两处<b>互斥且各仅一份</b>；
    /// 搜索自动展开/还原、三角点击、宿主重载（Open 刷新再 Load）等多路交错曾让同一批块残留在两处
    /// （正文逐次复制）或先 Clear 后插回失败（正文丢失），故这里做成自愈：换容器前先清空目标并防御性摘除旧父。</summary>
    public static void Toggle(Section section)
    {
        if (section.Tag is not DetailsState state) return;
        if (state.Open)
        {
            var toHide = new List<Block>();
            foreach (var b in section.Blocks)
                if (!ReferenceEquals(b, state.Summary)) toHide.Add(b);
            foreach (var b in toHide) section.Blocks.Remove(b);
            state.Hidden.Clear();          // 先清空：避免历史残留与本次正文叠加成多份
            state.Hidden.AddRange(toHide);
            state.Open = false;
        }
        else
        {
            var toShow = state.Hidden.ToList();
            state.Hidden.Clear();          // 先摘账再插回：即便插回中途异常也不至于两处都持有/都丢失
            foreach (var b in toShow)
            {
                Detach(b);                 // 防御：块若仍挂在别处（历史脏状态）先摘除，否则 Add 抛异常丢正文
                section.Blocks.Add(b);
            }
            state.Open = true;
        }
        if (state.Triangle != null) state.Triangle.Data = state.Open ? TriDown : TriRight;
        ApplyBar(section, state, state.Open);   // 左侧竖线与缩进随展开态显隐
    }

    /// <summary>折叠块左侧竖线与其缩进：展开＝accent 竖线 + 竖线与正文的间距（提示此处有展开的正文），
    /// 折叠＝无边框无内边距（收起后只剩一行摘要，竖线与缩进都失去指代对象，摘要行与普通段落左对齐）。
    /// 取不到 accent（无主题环境）时展开态也不着色，但缩进仍按展开态给。</summary>
    private static void ApplyBar(Section section, DetailsState state, bool open)
    {
        section.BorderBrush = open && state.Accent != null ? state.Accent : Brushes.Transparent;
        section.BorderThickness = new Thickness(open ? BarWidth : 0, 0, 0, 0);
        section.Padding = new Thickness(open ? BarGap : 0, 0, 0, 0);
    }

    /// <summary>把块从其当前父容器摘除（无父则不动）：保证块插入新容器前处于游离态。</summary>
    private static void Detach(Block b)
    {
        switch (b.Parent)
        {
            case Section ps: ps.Blocks.Remove(b); break;
            case FlowDocument pd: pd.Blocks.Remove(b); break;
            case ListItem li: li.Blocks.Remove(b); break;
            case TableCell tc: tc.Blocks.Remove(b); break;
        }
    }

    private static Paragraph MakeSummaryParagraph(string summary, DetailsState state, RenderContext? ctx)
    {
        var tri = MakeTriangle(state.Open, ctx);
        // 点击三角（整块方形命中区）切换：可编辑 RichTextBox 会在 MouseLeftButtonDown 捕获鼠标（选区/光标），
        // 子元素的 MouseLeftButtonUp 收不到 → 改在隧道阶段 PreviewMouseLeftButtonDown 拦截并标记已处理，
        // 既触发切换又阻止宿主捕获鼠标 / 拖动选区。闭包捕获 state（其 Section 已在 Build 里回填）。
        tri.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (state.Section != null) Toggle(state.Section);
            e.Handled = true;
        };

        var p = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, 2),
            FontWeight = FontWeights.SemiBold,   // 摘要略粗，示意可展开
        };
        var fg = ctx?.FgBrush ?? Resolve("BrushTextMain");
        if (fg != null) p.Foreground = fg;
        p.Inlines.Add(new InlineUIContainer(tri) { BaselineAlignment = BaselineAlignment.Center });
        p.Inlines.Add(new Run(summary ?? string.Empty));
        state.Summary = p;
        state.Triangle = tri;
        return p;
    }

    private static SquareHitTriangle MakeTriangle(bool open, RenderContext? ctx) => new()
    {
        Data = open ? TriDown : TriRight,
        Stretch = Stretch.Uniform,   // 24×24 viewBox 缩到目标尺寸
        Width = TriSize,
        Height = TriSize,            // 方形布局盒＝命中区（SquareHitTriangle 整盒可点）
        Margin = new Thickness(0, 0, TriGap, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Cursor = Cursors.Hand,
        // 三角用主题主色（accent），与待办勾选框 / 展开态左侧竖线同色，随用户所选主题变化；
        // 取不到 accent（无主题环境）回落中性灰
        Fill = ctx?.AccentBrush ?? Resolve("BrushAccent") ?? Brushes.Gray,
    };

    private static SolidColorBrush? Resolve(string key)
    {
        try { return Application.Current?.TryFindResource(key) as SolidColorBrush; }
        catch { return null; }
    }
}
