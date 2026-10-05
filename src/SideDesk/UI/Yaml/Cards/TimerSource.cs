using System;
using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 计时器卡片的数据源：把面板自有的计时器列表与编辑模式暴露给声明。
///
/// <para><c>timer.items</c> 是**类型直通**：行要的是 <see cref="TimerItem"/> 原对象（名称、运行态、
/// 起止时间、今日记录都取自它；宿主开关计时回写的也是它）。<c>timer.editMode</c> 决定编辑字形是否可见
/// （编辑模式是宿主的面板状态，经本源传入 —— 节点不读宿主状态）。</para>
/// </summary>
public sealed class TimerSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _editMode;

    public TimerSource(PanelItem item, bool editMode)
    {
        _item = item;
        _editMode = editMode;
    }

    /// <summary>运行态与列表变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "timer.items":
                value = _item.TimerItems ?? new List<TimerItem>();
                return true;
            // 布尔槽位按 "true"/"false" 字符串判（Ordinal）—— 与既有约定一致
            case "timer.editMode":
                value = _editMode ? "true" : "false";
                return true;
            default:
                value = null;
                return false;
        }
    }
}
