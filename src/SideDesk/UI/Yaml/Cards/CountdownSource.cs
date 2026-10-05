using System;
using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 倒计时卡片的数据源：把面板自有的倒计时列表与编辑模式暴露给声明。
///
/// <para><c>countdown.items</c> 是**类型直通**：行要的是 <see cref="CountdownItem"/> 原对象
/// （名称、运行态、总时长、剩余秒数、提醒方式都取自它；宿主启动/暂停结算回写的也是它）。
/// <c>countdown.editMode</c> 决定编辑字形是否可见（编辑模式是宿主的面板状态，经本源传入 ——
/// 节点不读宿主状态）。</para>
///
/// <para>与计时器卡同款：运行态与列表变化走宿主的全量重建（RenderPanels），本源不做增量通知。</para>
/// </summary>
public sealed class CountdownSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _editMode;

    public CountdownSource(PanelItem item, bool editMode)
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
            case "countdown.items":
                value = _item.CountdownItems ?? new List<CountdownItem>();
                return true;
            // 布尔槽位按 "true"/"false" 字符串判（Ordinal）—— 与既有约定一致
            case "countdown.editMode":
                value = _editMode ? "true" : "false";
                return true;
            default:
                value = null;
                return false;
        }
    }
}
