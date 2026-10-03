using System;
using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 数字员工卡片的数据源：把面板自有的「展示哪些员工」与列数暴露给声明。
///
/// <para><c>emp.items</c> 是**类型直通**：卡片要的是 <see cref="DigitalEmployee"/> 原对象
/// （头像路径、状态、技能摘要都取自它；悬停刷新回写的也是它的状态展示元素）。
/// 顺序由宿主按面板里记录的 Id 顺序解析后传入 —— 与好友卡同款：**解析（含缺失项过滤）归宿主**，
/// 因为它依赖面板状态与员工管理器，不是纯粹的取值。</para>
/// </summary>
public sealed class EmployeeSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly IReadOnlyList<DigitalEmployee> _shown;

    public EmployeeSource(PanelItem item, IReadOnlyList<DigitalEmployee> shown)
    {
        _item = item;
        _shown = shown;
    }

    /// <summary>列表与列数变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "emp.items":
                value = _shown;
                return true;
            case "emp.columnCount":
                value = Math.Clamp(_item.DigitalEmployeeColumns <= 0 ? 3 : _item.DigitalEmployeeColumns, 1, 5).ToString();
                return true;
            default:
                value = null;
                return false;
        }
    }
}
