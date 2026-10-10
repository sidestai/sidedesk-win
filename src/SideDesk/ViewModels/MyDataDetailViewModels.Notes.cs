using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>
/// 笔记详情：与便签详情同构（列表 + 点击行打开编辑浮窗 + 行内删除），
/// 数据源为各「记事」卡片的 per-panel <see cref="DeskNote"/>（经 <see cref="Services.IMyDataSeam"/> 汇总）。
/// 有意差异：笔记详情不带搜索框（便签详情用 StickyNoteSearchBox，占位文案为便签专用）。
/// <para>
/// 单独成文：ADR-0011「巨类只减不增」——<c>MyDataDetailViewModels.cs</c> 已进冻结名单，
/// 新增详情 VM 落到本文件而非继续堆大主文件。
/// </para>
/// </summary>
public sealed class NotesDetailViewModel : MyDataDetailViewModelBase
{
    private readonly Services.IMyDataSeam _seam;
    private readonly Action<Services.NoteRowData, Action> _openEditor;
    private List<Services.NoteRowData> _rows = new();
    private Services.OwnershipContext _ctx = new();

    public NotesDetailViewModel(Services.IMyDataSeam seam, Action<Services.NoteRowData, Action> openEditor)
        : base(Lang.T("notes.detailsTitle"))
    {
        _seam = seam;
        _openEditor = openEditor;
        _ = LoadAsync();
    }

    /// <summary>加载笔记并渲染（同时取一次归属上下文供行内说明使用）</summary>
    public async Task LoadAsync()
    {
        _rows = _seam.LoadNoteRows();
        _ctx = await _seam.LoadOwnershipAsync(_rows.Select(r => r.Panel.ServerId));
        Render();
    }

    /// <summary>重新渲染（删除 / 编辑后调用）</summary>
    public void Render()
    {
        var ordered = _rows.OrderByDescending(r => r.Note.UpdatedAt).ToList();
        SetRows(ordered.Select(BuildRow), Lang.T("settings.noNotesAdd"));
    }

    private MyDataRowViewModel BuildRow(Services.NoteRowData r)
    {
        string sub = Lang.TF("settings.itemUpdatedSummary", r.Location, _seam.OwnershipText(r.Panel, _ctx), r.Note.UpdatedAt);
        var actions = new List<MyDataRowAction>
        {
            new(Lang.T("common.delete"), new RelayCommand(() => Delete(r))),
        };
        return new MyDataRowViewModel(
            _seam.NotePreview(r.Note),
            sub,
            r.Note.Content.Length > 500 ? r.Note.Content.Substring(0, 500) + "…" : r.Note.Content,
            actions,
            new RelayCommand(() => OpenEditor(r)));
    }

    /// <summary>打开笔记编辑浮窗（保存后回写时间戳并刷新）</summary>
    public void OpenEditor(Services.NoteRowData row)
        => _openEditor(row, () =>
        {
            _seam.TouchNote(row.Note);
            Render();
        });

    /// <summary>删除一条笔记</summary>
    public void Delete(Services.NoteRowData row)
    {
        if (!Confirm(Lang.TF("notes.deleteNoteConfirm", row.Note.Preview))) return;
        _seam.DeleteNote(row);
        _rows.Remove(row);
        Render();
    }

    /// <summary>删除确认（由窗口接线为 ThemedMessageBox.Confirm）</summary>
    public Func<string, bool> Confirm { get; set; } = _ => true;
}
