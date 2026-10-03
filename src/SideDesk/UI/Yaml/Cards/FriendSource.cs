using System;
using System.Collections.Generic;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 好友卡片的数据源：把「本卡要展示哪些好友」暴露给声明。
///
/// <para><c>fr.items</c> 是**类型直通**：行要的是 <see cref="FriendUser"/> 原对象（头像、在线状态、
/// 昵称都取自它）。列表的解析（按面板记录的 Id 顺序从后端缓存里取、缺失项过滤）归宿主 ——
/// 它依赖面板状态与宿主缓存，与员工卡同款：**解析归宿主，取值归数据源**。</para>
/// </summary>
public sealed class FriendSource : IUiDataSource
{
    private readonly IReadOnlyList<FriendUser> _shown;

    public FriendSource(IReadOnlyList<FriendUser> shown) => _shown = shown;

    /// <summary>列表变化走宿主的全量重建（RenderPanels 或缓存加载完成后的重绘），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "fr.items":
                value = _shown;
                return true;
            default:
                value = null;
                return false;
        }
    }
}
