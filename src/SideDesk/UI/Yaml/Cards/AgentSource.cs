using System;
using System.Collections.Generic;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// AGENT 卡片的数据源（#877）：<c>agent.items</c> 类型直通 <see cref="AgentSession"/> 原对象列表，
/// 与好友卡同款「解析归宿主，取值归数据源」。实时刷新不走绑定重求值（宿主节点无值绑定），
/// 由宿主订阅 <see cref="AgentWatchService.Changed"/> 就地更新行或重建列表。
/// </summary>
public sealed class AgentSource : IUiDataSource
{
    private readonly AgentWatchService _service;

    /// <param name="service">监视服务；默认经组合根取用（ADR-0025），测试可传替身</param>
    public AgentSource(AgentWatchService? service = null)
    {
        _service = service ?? Composition.AppContainer.Resolve<AgentWatchService>();
    }

    /// <summary>列表变化走宿主的就地更新/重建，本源不做增量通知（与 FriendSource 同款）</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "agent.items":
                value = _service.Sessions;
                return true;
            default:
                value = null;
                return false;
        }
    }
}