using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 记事卡片的数据源：把面板自有的记事列表（per-panel 存储）与编辑模式暴露给声明。
/// 与 StickyNoteSource 同构。
/// </summary>
public sealed class DeskNoteSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _editMode;

    public DeskNoteSource(PanelItem item, bool editMode)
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
            case "dn.notes": value = Ordered(_item); return true;
            case "dn.editMode": value = _editMode ? "true" : "false"; return true;
            default: value = null; return false;
        }
    }

    /// <summary>渲染顺序：默认更新时间倒序；拖过之后由手工序接管（<see cref="ManualOrder"/>，#845），新记事仍落最前。</summary>
    public static List<DeskNote> Ordered(PanelItem item) =>
        ManualOrder.Apply(item.DeskNotes ?? new List<DeskNote>(), n => n.SortIndex, unsetGoesFirst: true,
                          src => src.OrderByDescending(n => n.UpdatedAt));
}
