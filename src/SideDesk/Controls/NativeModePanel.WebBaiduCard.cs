using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「百度搜索」卡片的宿主侧（[UI-2] #72 Stage 4e 批次）：构建声明式卡片
/// （<c>resources/ui/cards/web-baidu.yaml</c>）+ 宿主自绘节点 <see cref="WebViewNode"/>。
///
/// <para>这张卡几乎没有行为 —— 铺满卡片内容区的网页就是全部（填充模式：内容区无滚动条，
/// WebView 自带滚动），所以是自绘节点里最小的一个。宿主只做两件事：</para>
/// <list type="number">
/// <item>建卡：标题取自声明，失败时给降级提示（<c>DeclFailedTip</c>）；</item>
/// <item>**释放登记**：把节点的 <c>Dispose</c> 交给宿主的释放清单，在**全量重绘前**统一调用 ——
/// 与旧的 <c>_panelWebViews</c> 同一时点（WebView2 控件持有事件循环，漏放会泄漏浏览器进程）。</item>
/// </list>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片未引用宿主的私有状态名，但已登记进
/// check-ui-decoupling 规则 [5] 的受检名单（新分片默认不被扫，登记是主动加严）。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildWebBaiduCard(PanelItem item)
    {
        var source = new WebBaiduSource(item);
        var view = UiCardHost.Build("web-baidu", source, null, out var reason);
        if (view == null)
            return WrapWidget(Framework.Lang.T("nativePanel.baiduSearch"),
                DeclFailedTip("web-baidu", reason), item, fillContent: true);

        // 释放登记：节点自持释放，但**驱动时点仍归宿主**（全量重绘前），与旧实现语义一致
        if (((FrameworkElement)view.Element).Tag is WebViewNode node)
            TrackPanelDisposable(node.Dispose);

        return WrapWidget(UiCardHost.ResolveTitle(view.Document, source), view.Element, item, fillContent: true);
    }
}
