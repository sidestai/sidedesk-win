using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 待办卡片的数据源：把面板自有的待办列表暴露给声明。
///
/// <para><c>td.items</c> 是**类型直通**：行要的是 <see cref="TodoItem"/> 原对象（详情窗口、删除与
/// 右键菜单都按对象身份走）。排序（未完成在前）也归这里 —— 节点渲染与宿主 Wire 必须同序，
/// 两端都调 <see cref="Ordered"/>，不各写一份判据。</para>
/// </summary>
public sealed class TodoSource : IUiDataSource
{
    private readonly PanelItem _item;

    public TodoSource(PanelItem item) => _item = item;

    /// <summary>列表变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "td.items": value = Ordered(_item); return true;
            default: value = null; return false;
        }
    }

    /// <summary>
    /// 渲染顺序 —— 节点与宿主 Wire 共用的唯一口径。「未完成在前」恒为主键（勾选完成仍照常沉底，
    /// 拖拽也拖不跨组），组内默认保持原顺序（LINQ 排序稳定，旧实现同点）；拖过之后组内改由手工序接管
    /// （<see cref="ManualOrder"/>，#845），新待办落在未完成组末尾（与新增走 <c>Add</c> 的既有口径一致）。
    /// </summary>
    public static List<TodoItem> Ordered(PanelItem item) =>
        ManualOrder.Apply(item.TodoItems ?? new List<TodoItem>(), t => t.SortIndex, unsetGoesFirst: false,
                          src => src.OrderBy(t => t.IsDone), t => t.IsDone);
}
