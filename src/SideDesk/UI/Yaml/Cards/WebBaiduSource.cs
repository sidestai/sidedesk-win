using System;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 百度搜索卡片的数据源：目前只暴露起始地址（写死在旧实现里的 baidu.com）。
///
/// <para>地址走**绑定**而不是 YAML 字面量：文本槽位按 ADR-0017 §3 只接受 <c>@key</c> 或 <c>{path}</c>，
/// 而 URL 既不是词典键也不该被翻译 —— 绑定是唯一合规的表达方式，也顺带让「可配置起始页」这一天到来时
/// 只改这里一个点。</para>
/// </summary>
public sealed class WebBaiduSource : IUiDataSource
{
    /// <summary>起始地址（原样搬自旧实现）</summary>
    public const string StartUrl = "https://www.baidu.com";

    private readonly PanelItem _item;

    public WebBaiduSource(PanelItem item) => _item = item;

    /// <summary>地址是常量、卡片无增量数据，故本源不做通知（重绘由宿主驱动）</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "wb.url": value = StartUrl; return true;
            case "wb.hasUrl": value = string.IsNullOrEmpty(StartUrl) ? "false" : "true"; return true;
            default: value = null; return false;
        }
    }
}
