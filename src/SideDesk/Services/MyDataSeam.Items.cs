using System;
using System.Collections.Generic;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// <see cref="MyDataSeam"/> 的 per-panel 明细读取分片（便签 / 笔记 / 剪贴板）：
/// 都走 <c>WalkPanels</c> 汇总各面板的本地集合，删除 / 回写时间戳后经 <c>Manager.Save()</c> 落盘。
/// <para>
/// 单独成文：ADR-0011「巨类只减不增」——<c>MyDataSeam.cs</c> 已进冻结名单，新增的笔记明细
/// 与既有便签 / 剪贴板明细一并落到本分片，避免继续堆大主文件。
/// </para>
/// </summary>
internal sealed partial class MyDataSeam
{
    public List<StickyRowData> LoadStickyRows()
    {
        var rows = new List<StickyRowData>();
        WalkPanels((w, p) =>
        {
            if (p.StickyNotes == null) return;
            foreach (var n in p.StickyNotes) rows.Add(new StickyRowData(p, n, PanelLocation(w, p)));
        });
        return rows;
    }

    public void DeleteSticky(StickyRowData row)
    {
        row.Panel.StickyNotes?.RemoveAll(n => n.Id == row.Note.Id);
        Manager.Save();
    }

    public void TouchSticky(StickyNote note)
    {
        note.UpdatedAt = DateTime.Now;
        Manager.Save();
    }

    public bool StickyMatches(StickyNote note, string? keyword) => StickyNoteSearch.Matches(note, keyword);

    public string StickyPreview(StickyNote note) => note.Preview;

    public List<NoteRowData> LoadNoteRows()
    {
        var rows = new List<NoteRowData>();
        WalkPanels((w, p) =>
        {
            if (p.DeskNotes == null) return;
            foreach (var n in p.DeskNotes) rows.Add(new NoteRowData(p, n, PanelLocation(w, p)));
        });
        return rows;
    }

    public void DeleteNote(NoteRowData row)
    {
        row.Panel.DeskNotes?.RemoveAll(n => n.Id == row.Note.Id);
        Manager.Save();
    }

    public void TouchNote(DeskNote note)
    {
        note.UpdatedAt = DateTime.Now;
        Manager.Save();
    }

    public string NotePreview(DeskNote note) => note.Preview;

    public List<ClipboardRowData> LoadClipboardRows()
    {
        var rows = new List<ClipboardRowData>();
        WalkPanels((w, p) =>
        {
            if (p.ClipboardItems == null) return;
            foreach (var c in p.ClipboardItems) rows.Add(new ClipboardRowData(p, c, PanelLocation(w, p)));
        });
        return rows;
    }
}
