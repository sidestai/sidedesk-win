using System.Windows;
using System.Windows.Controls;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **Markdown 富文本节点**（#657）：把随包的**原生渲染器**
/// <see cref="Services.MarkdownFlowRenderer"/> 接进声明式白名单——标题 / 列表 / 引用 /
/// 表格 / 代码块 / 图片 / 数学它早就支持，此前只是**没暴露给卡片**。
///
/// <para>这是"补框架而不是补渲染能力"的第一例：DSH 的助手消息整篇是 Markdown，
/// 元桌这边缺的从来不是渲染器，是入口。</para>
///
/// <para><b>主题纪律</b>：前景色以**语义令牌名**交给渲染器（<c>text.main</c>），
/// 不在代码里出现颜色字面量——<c>check-theme-coupling</c> 对新文件要求零耦合额度。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderMarkdown(UiNode node, Ctx ctx, string here)
    {
        var viewer = new FlowDocumentScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
        };
        ApplyValueSlot(node, "text", ctx, here,
            v => viewer.Document = Services.MarkdownFlowRenderer.ToFlowDocument(v, "text.main"));
        ApplyCommon(viewer, node, ctx, here);
        return viewer;
    }
}
