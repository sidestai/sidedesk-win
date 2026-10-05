using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 打卡卡片的数据源：把面板自有的打卡项、列数与按钮样式暴露给声明。
///
/// <para><c>ci.items</c> 是**类型直通**：按钮要的是 <see cref="CheckInItem"/> 原对象
/// （打卡、编辑、删除都按对象身份走）。列数与样式是面板级设置，按标量给出；
/// 样式取值与宿主的样式菜单词表一致（四种），缺省 <c>IconTextVertical</c>。</para>
/// </summary>
public sealed class CheckInSource : IUiDataSource
{
    private readonly PanelItem _item;

    public CheckInSource(PanelItem item) => _item = item;

    /// <summary>列表与设置变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "ci.items":
                value = _item.CheckInItems ?? new List<CheckInItem>();
                return true;
            case "ci.columnCount":
                value = Math.Clamp(_item.CheckInColumns <= 0 ? 1 : _item.CheckInColumns, 1, 4).ToString();
                return true;
            case "ci.buttonStyle":
                value = string.IsNullOrEmpty(_item.CheckInStyle) ? "IconTextVertical" : _item.CheckInStyle;
                return true;
            default:
                value = null;
                return false;
        }
    }
}
