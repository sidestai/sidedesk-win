namespace SideDesk.ViewModels;

/// <summary>
/// 环境体检报告中的一行（硬件摘要行或工具探测结果行）。
/// <para>
/// 只承载**语义**标志（是否强调 / 是否分节起点 / 是否未探测到），
/// 具体呈现（字重、颜色、间距）由 XAML 的 DataTemplate 决定 ——
/// 这样换样式不必改 ViewModel。
/// </para>
/// </summary>
public sealed class EnvScanLine
{
    /// <summary>行文本（已按当前语言格式化）</summary>
    public required string Text { get; init; }

    /// <summary>强调行（CPU 摘要行、工具分类小标题）</summary>
    public bool IsEmphasized { get; init; }

    /// <summary>分节起点（工具分类小标题）；视图据此加大上边距</summary>
    public bool IsSectionStart { get; init; }

    /// <summary>未探测到（工具缺失）；视图据此弱化前景色</summary>
    public bool IsMissing { get; init; }
}
