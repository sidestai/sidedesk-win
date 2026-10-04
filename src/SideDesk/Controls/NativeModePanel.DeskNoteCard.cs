using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「记事」卡片的宿主侧：构建声明式卡片（<c>resources/ui/cards/desk-notes.yaml</c>）+ 宿主自绘节点 <see cref="DeskNoteBoardNode"/>。
/// 与 NativeModePanel.StickyCard.cs 同构。
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildDeskNotesCard(PanelItem item)
    {
        item.DeskNotes ??= new List<DeskNote>();

        var source = new DeskNoteSource(item, CardCtx.IsEditMode);
        var view = UiCardHost.Build("desk-notes", source, null, out var reason);
        if (view == null)
            return WrapWidget(Framework.Lang.T("common.notes"), DeclFailedTip("desk-notes", reason), item);

        var board = (DeskNoteBoardNode)((FrameworkElement)view.Element).Tag;
        var ordered = DeskNoteSource.Ordered(item);

        for (var i = 0; i < board.Rows.Count && i < ordered.Count; i++)
            WireDeskNoteRow(item, ordered[i], board.Rows[i].Row, board.Rows[i].Delete);

        UIElement content = view.Element;
        if (ordered.Count == 0)
        {
            var stack = new StackPanel();
            stack.Children.Add(content);
            stack.Children.Add(BuildEmptyAddTip(
                Framework.Lang.T("notes.noNotesClick"), () => AddDeskNote(item)));
            content = stack;
        }

        Services.UiWarmup.RegisterScene("desknotes.preview", () =>
        {
            var owner = CardCtx.MainWindow;
            return owner != null ? GetDeskNoteFlyout().WarmupAsync(owner) : Task.CompletedTask;
        });
        Services.UiWarmup.TriggerScene("desknotes.preview", Dispatcher);

        return WrapWidget(Framework.Lang.T("common.notes"), content, item,
            CardCtx.IsEditMode ? null : () => AddDeskNote(item),
            addMenuHeader: Framework.Lang.T("notes.addNote"));
    }

    /// <summary>一行记事的宿主行为：点击打开编辑器、✕ 删除、右键菜单</summary>
    private void WireDeskNoteRow(PanelItem item, DeskNote note, FrameworkElement row, Button delete)
    {
        var noteMenu = new ContextMenu();
        var deleteNoteItem = new MenuItem { Header = Framework.Lang.T("notes.deleteNote") };
        deleteNoteItem.Click += (_, _) => RemoveDeskNote(item, note);
        noteMenu.Items.Add(deleteNoteItem);

        var noteHideMi = new MenuItem
        {
            Header = Framework.Lang.T("common.hideModuleFrame"),
            IsCheckable = true,
            IsChecked = item.HideFrame
        };
        noteHideMi.Click += (_, _) =>
        {
            item.HideFrame = noteHideMi.IsChecked;
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        noteMenu.Items.Add(noteHideMi);
        row.ContextMenu = noteMenu;

        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            OpenDeskNoteCardEditor(item, note);
        };

        delete.Click += (_, e) =>
        {
            RemoveDeskNote(item, note);
            e.Handled = true;
        };
    }

    private void RemoveDeskNote(PanelItem item, DeskNote note)
    {
        item.DeskNotes?.RemoveAll(n => n.Id == note.Id);
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }

    /// <summary>新建记事：不立即写入存储，输入内容或显式保存时才正式提交</summary>
    private void AddDeskNote(PanelItem item)
    {
        item.DeskNotes ??= new List<DeskNote>();
        var notes = item.DeskNotes;
        OpenDeskNoteCardEditor(item, new DeskNote(), onCommitNew: n => notes.Insert(0, n));
    }

    /// <summary>打开记事编辑浮窗</summary>
    private void OpenDeskNoteCardEditor(PanelItem item, DeskNote note, Action<DeskNote>? onCommitNew = null)
    {
        var owner = CardCtx.MainWindow;
        if (owner == null) return;

        var flyout = GetDeskNoteFlyout();
        double noteLeft = owner.GetFlyoutLeft(420);

        flyout.Show(owner,
            noteLeft,
            owner.Top, 300, owner.Height,
            note, () =>
            {
                note.UpdatedAt = DateTime.Now;
                CardCtx.ConfigManager?.Save();
                RenderPanels();
            },
            onCommitNew);
    }
}
