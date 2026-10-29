using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 剪贴板收藏卡片的数据源：把面板自有的收藏列表与编辑模式暴露给声明。
///
/// <para><c>cb.items</c> 是**类型直通**：行要的是 <see cref="ClipboardSavedItem"/> 原对象
/// （复制/删除/右键菜单都按 Id 与内容走，压成标量会丢身份）。排序（收藏时间倒序）也归这里 ——
/// 节点渲染与宿主 Wire 必须同序，两端都调 <see cref="Ordered"/>。</para>
/// </summary>
public sealed class ClipboardSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _editMode;

    public ClipboardSource(PanelItem item, bool editMode)
    {
        _item = item;
        _editMode = editMode;
    }

    /// <summary>列表与模式变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "cb.items": value = Ordered(_item); return true;
            // 布尔槽位按 "true"/"false" 字符串判（Ordinal）—— 与既有数据源的约定一致
            case "cb.editMode": value = _editMode ? "true" : "false"; return true;
            default: value = null; return false;
        }
    }

    /// <summary>
    /// 渲染顺序 —— 节点与宿主 Wire 共用的唯一口径。默认收藏时间倒序（原样搬自旧实现）；
    /// 拖过之后改由手工序接管（<see cref="ManualOrder"/>，#845），新收藏仍落最前。
    /// </summary>
    public static List<ClipboardSavedItem> Ordered(PanelItem item) =>
        ManualOrder.Apply(item.ClipboardItems ?? new List<ClipboardSavedItem>(), c => c.SortIndex, unsetGoesFirst: true,
                          src => src.OrderByDescending(c => c.SavedAt));
}
