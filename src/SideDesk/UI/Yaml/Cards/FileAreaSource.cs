using System;
using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 文件区卡片的数据源：把面板自有的项列表、布局与列数、编辑模式暴露给声明。
///
/// <para><c>fileArea.items</c> 是**类型直通**：行要的是 <see cref="FileAreaItem"/> 原对象
/// （路径、显示名、别名、是否目录、是否云文件都取自它；宿主接线时打开的也是它）。
/// 另外三个槽位是**结构性参数**：<c>fileArea.layout</c>（List / LargeIcons / SmallIcons / Popup）、
/// <c>fileArea.columns</c>（1~4，节点会自行 Clamp）、<c>fileArea.editMode</c>（决定编辑模式的
/// 删除钮与悬停显形）—— 布局与列数属面板状态、编辑模式属宿主状态，节点不读它们。</para>
///
/// <para>列表或参数变化走宿主的全量重建（RenderPanels），本源不做增量通知。</para>
/// </summary>
public sealed class FileAreaSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _editMode;

    public FileAreaSource(PanelItem item, bool editMode)
    {
        _item = item;
        _editMode = editMode;
    }

    /// <summary>列表与布局变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "fileArea.items":
                value = _item.FileItems ?? new List<FileAreaItem>();
                return true;
            case "fileArea.layout":
                value = _item.FileAreaLayout;
                return true;
            // 卡片标题（Popup 布局的 label 用：去开头 emoji + 项数）
            case "fileArea.title":
                value = _item.Title;
                return true;
            // 数字槽位按不变文化的十进制字符串给（与既有约定一致）
            case "fileArea.columns":
                value = _item.FileAreaColumns.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            // 布尔槽位按 "true"/"false" 字符串判（Ordinal）—— 与既有约定一致
            case "fileArea.editMode":
                value = _editMode ? "true" : "false";
                return true;
            default:
                value = null;
                return false;
        }
    }
}
