using System;
using System.Threading;
using System.Windows;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 内嵌网页节点与百度搜索卡（[UI-2] #72 Stage 4e 批次）。钉住：① 卡片声明通过校验且渲染出
/// WebView2 控件；② 地址经数据源给（URL 走绑定，不做字面量）；③ 释放幂等（宿主在全量重绘前调用）。
///
/// <para><b>刻意不测</b>：初始化与导航 —— 那会拉起浏览器进程（<c>EnsureCoreWebView2Async</c> 在
/// <c>Loaded</c> 里，无宿主窗口的测试环境下不会触发），属 Windows 侧验收工具的活。</para>
/// </summary>
public class WebViewNodeTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA 线程未在 60s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    [Fact]
    public void 数据源_给出起始地址_且未知路径为假()
    {
        var src = new WebBaiduSource(new PanelItem());

        Assert.True(src.TryGet("wb.url", out var url));
        Assert.Equal(WebBaiduSource.StartUrl, url);
        Assert.True(src.TryGet("wb.hasUrl", out var has));
        Assert.Equal("true", has);
        Assert.False(src.TryGet("wb.nope", out _));
    }

    [Fact]
    public void 节点工厂_产出WebView2控件_且释放幂等()
    {
        Sta(() =>
        {
            var el = WebViewNode.Create("https://example.invalid/");
            var view = Assert.IsType<Microsoft.Web.WebView2.Wpf.WebView2>(el);

            var node = Assert.IsType<WebViewNode>(view.Tag);
            Assert.Equal("https://example.invalid/", node.Url);

            node.Dispose();
            node.Dispose();   // 幂等：宿主与退出兜底可能各调一次
        });
    }

    [Fact]
    public void 真卡片声明_通过校验并渲染出节点与标题()
    {
        Sta(() =>
        {
            var src = new WebBaiduSource(new PanelItem());
            var view = UiCardHost.Build("web-baidu", src, null, out var reason);

            Assert.True(view != null, $"卡片声明没通过校验或渲染：{reason}");
            var wv = Assert.IsType<Microsoft.Web.WebView2.Wpf.WebView2>(view!.Element);
            Assert.IsType<WebViewNode>(wv.Tag);
            Assert.Equal(Lang.T("nativePanel.baiduSearch"), UiCardHost.ResolveTitle(view.Document, src));

            ((WebViewNode)wv.Tag).Dispose();   // 测试里不留未释放的 WebView2
        });
    }
}
