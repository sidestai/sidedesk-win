using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SideDesk.Controls;

/// <summary>
/// 便签/记事 Markdown 原生预览控件（#349，替代 <c>MarkdownPreviewHost</c>）：
/// FlowDocumentScrollViewer 承载 <see cref="Services.MarkdownFlowRenderer"/> 产出的 FlowDocument，
/// 零 WebView2、零 HTML、零外部脚本。
///
/// <para><b>API 对齐旧 <c>MarkdownPreviewHost</c></b>（便签面板接线不动）：
/// <c>Render(string)</c> 入参改为 Markdown 原文（旧契约是 HTML）；其余
/// <c>EnsureReadyAsync</c> / <c>WaitFirstRenderAsync</c> / <c>MakeInteractive</c> /
/// <c>Clear</c> / <c>PushTheme</c> / <c>Dispose</c> / 事件签名保持兼容。</para>
///
/// <para><b>mermaid</b>：块级 mermaid 占位由 <see cref="Services.MermaidRenderEngine"/> 异步填图，
/// 完成后用 <c>Dispatcher</c> 替换占位内容。</para>
/// </summary>
public sealed class MarkdownPreviewControl : Border, IDisposable
{
    private readonly FlowDocumentScrollViewer _viewer;
    private bool _disposed;
    private bool _ready = true;   // 原生渲染无异步初始化
    private string _pendingMarkdown = "";
    private int _pendingMermaid;
    private readonly TaskCompletionSource<bool> _firstRenderTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>渲染完成（mermaid 计数、块数等——签名兼容旧宿主的 Rendered(ms,katex,prism,mermaid)）</summary>
    public event Action<int, int, int, int>? Rendered;

    /// <summary>正文双击 → 切回编辑态</summary>
    public event Action? DoubleClicked;

    /// <summary>点击外链</summary>
    public event Action<string>? LinkClicked;

    /// <summary>渲染失败（降级信号）</summary>
    public event Action<string>? Failed;

    public MarkdownPreviewControl()
    {
        Background = Brushes.Transparent;
        Visibility = Visibility.Collapsed;

        _viewer = new FlowDocumentScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
        };
        _viewer.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) DoubleClicked?.Invoke();
        };
        Child = _viewer;
    }

    /// <summary>宿主控件本体（加进便签面板内容区）。</summary>
    public FrameworkElement Element => this;

    /// <summary>原生渲染永远就绪（兼容旧异步初始化契约）。</summary>
    public Task<bool> EnsureReadyAsync() => Task.FromResult(_ready && !_disposed);

    /// <summary>
    /// 推入 Markdown 原文渲染（旧契约传 HTML，此处改为原文）。
    /// 页面未就绪时暂存（兼容旧 Pending 语义；原生渲染下基本同步完成）。
    /// </summary>
    public void Render(string markdown)
    {
        if (_disposed) return;
        _pendingMarkdown = markdown ?? "";
        try
        {
            var doc = Services.MarkdownFlowRenderer.ToFlowDocument(_pendingMarkdown);
            _viewer.Document = doc;
            HookHyperlinks(doc);
            _firstRenderTcs.TrySetResult(true);
            _ = FillMermaidBlocksAsync(doc);
            Rendered?.Invoke(0, 0, 0, 0);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"原生预览渲染失败: {ex.Message}");
            Failed?.Invoke(ex.Message);
        }
    }

    /// <summary>等首帧（原生渲染基本同步，立即完成；兼容旧异步等待契约）。</summary>
    public Task<bool> WaitFirstRenderAsync(int budgetMs) =>
        _firstRenderTcs.Task.IsCompleted
            ? Task.FromResult(true)
            : Task.WhenAny(_firstRenderTcs.Task, Task.Delay(budgetMs)).ContinueWith(
                t => t.Result == _firstRenderTcs.Task, TaskContinuationOptions.ExecuteSynchronously);

    /// <summary>渲染就绪后转成正式可见可交互。</summary>
    public void MakeInteractive()
    {
        Opacity = 1;
        IsHitTestVisible = true;
        Visibility = Visibility.Visible;
    }

    /// <summary>切回编辑态：清空内容（释放渲染对象）。</summary>
    public void Clear()
    {
        if (_disposed) return;
        _pendingMarkdown = "";
        _viewer.Document = new FlowDocument();
    }

    /// <summary>主题变化：用缓存的原文重跑渲染（颜色在 <see cref="Services.MarkdownFlowRenderer"/> 里实时解析）。</summary>
    public void PushTheme()
    {
        if (_disposed || string.IsNullOrEmpty(_pendingMarkdown)) return;
        Render(_pendingMarkdown);
    }

    // ---------- 内部 ----------

    /// <summary>给文档内 Hyperlink 挂 RequestNavigate → LinkClicked 事件。</summary>
    private void HookHyperlinks(FlowDocument doc)
    {
        foreach (var block in doc.Blocks)
            HookHyperlinksInBlock(block);
    }

    private void HookHyperlinksInBlock(Block block)
    {
        switch (block)
        {
            case Paragraph p:
                foreach (var inl in p.Inlines) HookHyperlinksInInline(inl);
                break;
            case Section s:
                foreach (var child in s.Blocks) HookHyperlinksInBlock(child);
                break;
            case List l:
                foreach (var item in l.ListItems)
                    foreach (var child in item.Blocks) HookHyperlinksInBlock(child);
                break;
            case System.Windows.Documents.Table t:
                foreach (var group in t.RowGroups)
                    foreach (var row in group.Rows)
                        foreach (var cell in row.Cells)
                            foreach (var child in cell.Blocks) HookHyperlinksInBlock(child);
                break;
        }
    }

    private void HookHyperlinksInInline(Inline inline)
    {
        if (inline is Hyperlink h)
        {
            h.RequestNavigate += (_, e) =>
            {
                var uri = e.Uri?.ToString() ?? h.NavigateUri?.ToString();
                if (!string.IsNullOrEmpty(uri)) LinkClicked?.Invoke(uri);
            };
        }
        else if (inline is Span span)
        {
            foreach (var child in span.Inlines) HookHyperlinksInInline(child);
        }
    }

    /// <summary>遍历文档找 mermaid 占位（Tag 前缀），异步渲图后替换内容。</summary>
    private async Task FillMermaidBlocksAsync(FlowDocument doc)
    {
        var placeholders = new System.Collections.Generic.List<(BlockUIContainer container, string source)>();
        foreach (var block in doc.Blocks)
            CollectMermaid(block, placeholders);

        if (placeholders.Count == 0) return;
        _pendingMermaid = placeholders.Count;

        foreach (var (container, source) in placeholders)
        {
            var img = await Services.MermaidRenderEngine.RenderAsync(source);
            if (_disposed) return;
            if (img != null)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    container.Child = new Image
                    {
                        Source = img,
                        Stretch = Stretch.Uniform,
                        MaxWidth = 560,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    };
                }, DispatcherPriority.Normal);
            }
            // img == null：保留等宽源码占位（降级约定）
            if (System.Threading.Interlocked.Decrement(ref _pendingMermaid) == 0)
                Rendered?.Invoke(0, 0, 0, placeholders.Count);
        }
    }

    private static void CollectMermaid(Block block, System.Collections.Generic.List<(BlockUIContainer, string)> list)
    {
        if (block is BlockUIContainer { Tag: string tag } container
            && tag.StartsWith(Services.MarkdownFlowRenderer.MermaidTagPrefix, StringComparison.Ordinal))
        {
            list.Add((container, tag.Substring(Services.MarkdownFlowRenderer.MermaidTagPrefix.Length)));
            return;
        }
        if (block is Section s)
            foreach (var child in s.Blocks) CollectMermaid(child, list);
        else if (block is List l)
            foreach (var item in l.ListItems)
                foreach (var child in item.Blocks) CollectMermaid(child, list);
        else if (block is System.Windows.Documents.Table t)
            foreach (var group in t.RowGroups)
                foreach (var row in group.Rows)
                    foreach (var cell in row.Cells)
                        foreach (var child in cell.Blocks) CollectMermaid(child, list);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _viewer.Document = null;
            Child = null;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"原生预览释放失败: {ex.Message}");
        }
    }
}
