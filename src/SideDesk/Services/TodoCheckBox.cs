using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SideDesk.Services;

/// <summary>待办项勾选态：挂在 InlineUIContainer.Tag 上，回写时据此产出 "- [ ]" / "- [x]"（同 FlowBlockMeta / DetailsState 的增量挂标签思路）。
/// 必须 public：撤销单元对含勾选框的选区调 XamlWriter.Save 时会序列化 Tag，非公共类型抛 InvalidOperationException（#793）；
/// 状态字段保持 field（非 property），XamlWriter 只写 property，避免把 Container/Box 的引用环写进撤销快照。</summary>
public sealed class TodoCheckState
{
    public bool Checked;
    public Path? Box;                       // 矢量方框：切换时换几何
    public InlineUIContainer? Container;    // 承载 Path（Toggle 用：定位所在段落）
}

/// <summary>便签待办项勾选框（宿主自绘矢量，同 DetailsBlock 的三角）
///
/// 为什么不用 ☐/☑ 文本字形：这两个码位落在不同字体回退上，度量不一致——未选中的方块偏小、带勾的偏大，
/// 同一条笔记里两种状态看着不像同一个控件。矢量绘制后两态尺寸恒等、随主题 accent 着色。</summary>
internal static class TodoCheckBox
{
    /// <summary>历史字形：早期版本用文本字形承载勾选态，旧笔记里可能残留（也可能是用户手打的）。
    /// 渲染侧遇到段首字形会改画成矢量勾选框，回写时归一回 <c>- [ ]</c>/<c>- [x]</c>（旧数据自愈）。</summary>
    public const char UncheckedGlyph = '\u2610';   // ☐
    public const char CheckedGlyph = '\u2611';     // ☑

    public static bool IsGlyph(char c) => c == UncheckedGlyph || c == CheckedGlyph;

    private const double BoxSize = 12;    // 方框显示尺寸（两态一致）
    private const double BoxGap = 5;      // 方框与正文的间距

    private static readonly Geometry BoxOnly = Geometry.Parse("M4 4h16v16H4z");                            // 24 视框：空方框（描边）
    private static readonly Geometry BoxChecked = Geometry.Parse("M4 4h16v16H4z M7.5 12.3l3 3.1 6.2-6.9");  // 方框 + 勾

    /// <summary>构建勾选框（内联容器包矢量 Path）。</summary>
    public static InlineUIContainer Build(bool isChecked, RenderContext? ctx)
    {
        var state = new TodoCheckState { Checked = isChecked };
        var path = new Path
        {
            Width = BoxSize,
            Height = BoxSize,
            Margin = new Thickness(0, 0, BoxGap, 0),
            Stretch = Stretch.Uniform,
            // Fill 必须给透明而不能留 null：Shape 在 Fill=null 时内部不参与命中测试，
            // 只有那圈描边能点中——点空心框中间会毫无反应（DetailsBlock 的三角是实心 Fill 所以没这问题）
            Fill = Brushes.Transparent,
            Stroke = ctx?.AccentBrush ?? Resolve("BrushAccent") ?? Brushes.Gray,
            StrokeThickness = 2,
            Data = isChecked ? BoxChecked : BoxOnly,
            Cursor = Cursors.Hand,
            Tag = state,   // 供宿主命中测试反查勾选态（编辑面自己切换以便标脏保存）
        };
        path.PreviewMouseLeftButtonDown += (_, e) => { Toggle(state); e.Handled = true; };
        state.Box = path;
        state.Container = new InlineUIContainer(path) { BaselineAlignment = BaselineAlignment.Center, Tag = state };
        return state.Container;
    }

    /// <summary>切换勾选态：换几何 + 给该待办项正文（勾选框之后的内联）加/撤删除线。</summary>
    public static void Toggle(TodoCheckState state)
    {
        state.Checked = !state.Checked;
        if (state.Box != null) state.Box.Data = state.Checked ? BoxChecked : BoxOnly;

        // 删除线只作用于勾选框之后的正文（即"整行"）：逐个内联置 TextDecorations。
        // 不用 TextRange.ApplyPropertyValue——它按区间施加会拆 Span、把边界字符卷进范围，状态就绑不到内联上了。
        var para = state.Container?.Parent as Paragraph;
        if (para == null) return;
        bool after = false;
        foreach (var inl in para.Inlines)
        {
            if (!after) { if (ReferenceEquals(inl, state.Container)) after = true; continue; }
            // 首个正文 Run 可能带前导空格（旧数据由 Markdig 把 "[x] " 的空格留给字面量）→ 去掉，间距已由方框给
            if (inl is Run r && r.Text != null && r.Text.StartsWith(' ')) r.Text = r.Text.TrimStart(' ');
            inl.TextDecorations = state.Checked ? TextDecorations.Strikethrough : null;
        }
    }

    private static Brush? Resolve(string key) => Application.Current?.TryFindResource(key) as Brush;
}
