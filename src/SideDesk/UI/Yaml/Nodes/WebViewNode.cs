using System;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 内嵌网页（宿主自绘节点，ADR-0017 §5）：一个铺满卡片内容区的 WebView2，加载声明给出的地址。
/// 这是注册表里 <c>planned</c> 的 <c>WebView</c> 节点的实现 —— 上线一个节点 = 同时改注册表与
/// <c>UiRenderer.RenderableTypes</c>（ADR-0017 §6）。
///
/// <para><b>释放语义与旧实现对等</b>：节点提供幂等 <see cref="Dispose"/>，宿主在**全量重绘前**统一调用
/// （与旧的 <c>_panelWebViews</c> 清单同一时点）。刻意**不挂 <c>Unloaded</c>** —— 整块面板被暂时换出
/// （如页签切换）也会触发 Unloaded，那时释放会让回来的卡片变成死控件；重绘才是真正的终结时点。</para>
///
/// <para><b>退出兜底</b>：<c>App.DisposeWebView2InVisualTree</c> 的视觉树遍历认裸 <c>WebView2</c>，
/// 进程退出时够得着本节点（WebView2 控件持有事件循环，漏放会吊住进程）。本文件实例化 <c>WebView2</c>
/// 并自带 <c>Dispose</c> 调用，满足 <c>check-wiring</c> 第 [3/4] 条按文件判的那道。</para>
///
/// <para><b>初始化时机</b>：<c>Loaded</c> 里做（重复附加不重复导航），共享 <c>WebView2Shared</c> 的环境与
/// 用户数据目录；失败只记日志不抛 —— 一张卡初始化失败不该让面板树崩掉。</para>
/// </summary>
public sealed class WebViewNode
{
    private readonly WebView2 _view;
    private readonly string _url;
    private bool _ready;
    private bool _disposed;

    private WebViewNode(WebView2 view, string url)
    {
        _view = view;
        _url = url;
    }

    /// <summary>工厂：建 WebView2 并挂初始化。<paramref name="url"/> 为空则不导航（留白板）。</summary>
    public static UIElement Create(string url)
    {
        var view = new WebView2();
        var node = new WebViewNode(view, url);
        view.Tag = node;   // 宿主取回实例（释放登记）

        view.Loaded += async (_, _) =>
        {
            // 重复附加（置顶切换/局部刷新）时不重复初始化与导航
            if (node._ready || node._disposed) return;
            try
            {
                await view.EnsureCoreWebView2Async(await SideDesk.Services.WebView2Shared.GetAsync());
                if (!string.IsNullOrEmpty(node._url))
                    view.CoreWebView2.Navigate(node._url);
                node._ready = true;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[WebView] init failed: {ex.Message}");
            }
        };

        return view;
    }

    /// <summary>控制台可见的地址（宿主与测试用；声明里经数据源给）</summary>
    public string Url => _url;

    /// <summary>释放 WebView2（幂等；宿主在全量重绘前调用）</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.Dispose();
    }
}
