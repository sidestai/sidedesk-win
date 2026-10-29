using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 便签卡片的数据源：把面板自有的便签列表（per-panel 存储）与编辑模式暴露给声明。
///
/// <para><c>sn.notes</c> 是**类型直通**：节点要的是 <see cref="StickyNote"/> 原对象
/// （预览文本、内容截断、右键菜单都按对象身份走，压成标量字段会丢身份）。排序（更新时间倒序）
/// 也归这里 —— 节点渲染与宿主 Wire 必须同序，两端都调 <see cref="Ordered"/>，不各写一份判据。</para>
/// </summary>
public sealed class StickyNoteSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _editMode;

    public StickyNoteSource(PanelItem item, bool editMode)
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
            case "sn.notes": value = Ordered(_item); return true;
            // 布尔槽位按 "true"/"false" 字符串判（Ordinal）—— 与既有数据源的约定一致
            case "sn.editMode": value = _editMode ? "true" : "false"; return true;
            default: value = null; return false;
        }
    }

    /// <summary>
    /// 渲染顺序 —— 节点与宿主 Wire 共用的唯一口径。默认是更新时间倒序（原样搬自旧实现）；
    /// 用户长按拖过之后改由手工序接管（<see cref="ManualOrder"/>，#845），新便签仍落在最前
    /// （与新增走 <c>Insert(0)</c> 的既有口径一致）。
    /// </summary>
    public static List<StickyNote> Ordered(PanelItem item) =>
        ManualOrder.Apply(item.StickyNotes ?? new List<StickyNote>(), n => n.SortIndex, unsetGoesFirst: true,
                          src => src.OrderByDescending(n => n.UpdatedAt));
}
