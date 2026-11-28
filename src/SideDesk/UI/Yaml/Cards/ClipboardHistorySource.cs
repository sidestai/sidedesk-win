using System;
using System.Collections.Generic;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 剪贴板历史卡片的数据源：暴露**全局**剪贴板历史（<see cref="ClipboardService"/> 单例，
/// 与 MCP / AI 工具共享同一份数据 —— 不是 per-panel 存储）。
///
/// <para><c>ch.items</c> 是**类型直通**：行要的是 <see cref="ClipboardEntry"/> 原对象（复制、删除、
/// 拖拽都按对象身份走）。变化**不走 <c>Changed</c>**：服务事件由宿主订阅后调用节点的原地重建
/// （剪贴板复制频繁，整卡重绘代价不成比例），本源只负责按请求取当前快照。</para>
/// </summary>
public sealed class ClipboardHistorySource : IUiDataSource
{
    /// <summary>历史变化由宿主的服务订阅 + 节点原地重建驱动，本源不做通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "ch.items":
                value = Composition.AppContainer.Resolve<ClipboardService>().ClipboardHistory;
                return true;
            default:
                value = null;
                return false;
        }
    }
}
