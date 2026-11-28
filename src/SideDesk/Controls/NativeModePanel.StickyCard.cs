using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「便签」卡片的宿主侧（[UI-2] #72 Stage 4e 批次）：构建声明式卡片
/// （<c>resources/ui/cards/sticky-notes.yaml</c>）+ 宿主自绘节点 <see cref="StickyBoardNode"/>。
///
/// <para><b>混合形态</b>（同 signal-light / image-carousel）：行视觉与 hover 显隐在节点里；
/// 每行的点击切换黄色桌面便签显隐、✕ 删除、右键菜单需要悬浮窗与配置保存，全在宿主 —— 宿主按位置
/// <c>Rows[i] ↔ 排序后第 i 条便签</c> 接线（节点与宿主同走 <see cref="StickyNoteSource.Ordered"/>，
/// 排序口径只有一份）。</para>
///
/// <para><b>刷新粒度（#883）</b>：删除/落盘等项级回调走宿主的 <c>RefreshSinglePanel</c> 只重建本卡，
/// 其余卡保持滚动位置与运行状态（旧 <c>RefreshPanelStickyNotes</c> 局部路径迁移时曾并入全量重绘，
/// #883 以单卡粒度恢复）；结构性变更仍走全量重绘。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>（<c>CardCtx</c>）：本分片不出现宿主的私有
/// 状态名（check-ui-decoupling 规则 [5] 已把本文件登记进受检名单）。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildStickyNotesCard(PanelItem item)
    {
        // 便签数据 per-panel 存储：新建/导入的卡片一律从空列表开始。
        // 旧版全局库（sticky-notes.json）已在升级后首次启动时由 WindowConfigManager.Load 一次性迁入遗留卡片，
        // 不能在此处再播种，否则导入分享得到的新卡片会被全局遗留数据污染
        item.StickyNotes ??= new List<StickyNote>();

        var source = new StickyNoteSource(item, CardCtx.IsEditMode);
        var view = UiCardHost.Build("sticky-notes", source, null, out var reason);
        if (view == null)
            return WrapWidget(Framework.Lang.T("nativePanel.stickyNotes"), DeclFailedTip("sticky-notes", reason), item);

        var board = (StickyBoardNode)((FrameworkElement)view.Element).Tag;
        var ordered = StickyNoteSource.Ordered(item);

        // 宿主 Wire：位置对应是节点契约（Rows[i] ↔ ordered[i]）
        for (var i = 0; i < board.Rows.Count && i < ordered.Count; i++)
            WireStickyRow(item, ordered[i], board.Rows[i].Row, board.Rows[i].Delete);
        CardRowSort.AttachDerived(CardCtx, view.Element, ordered, (n, i) => n.SortIndex = i);   // 长按拖拽调序（#845）

        // 开机/重绘恢复钉选（issue #300 + #486）：仅恢复「仍钉选且未被用户关闭」的便签——DeskClosed 由 ✕/侧栏收起置位并落盘，
        // 故重绘不会把用户关掉的便签弹回；Open 幂等（已开只刷新回调与内容），每次 RenderPanels 重放安全。
        foreach (var n in ordered)
            if (n.Pinned && !n.DeskClosed)
                Services.StickyDesktopService.Open(n, () => CardCtx.ConfigManager?.Save(), () => CloseStickyDesk(n), OwnerWindow());

        // 空态：点击提示直接新建（与旧实现同点 —— 编辑模式下也可点）
        UIElement content = view.Element;
        if (ordered.Count == 0)
        {
            var stack = new StackPanel();
            stack.Children.Add(content);
            stack.Children.Add(BuildEmptyAddTip(
                Framework.Lang.T("nativePanel.noStickyNotesClick"), () => AddStickyNote(item)));
            content = stack;
        }

        return WrapWidget(Framework.Lang.T("nativePanel.stickyNotes"), content, item,
            CardCtx.IsEditMode ? null : () => AddStickyNote(item));
    }

    /// <summary>一行便签的宿主行为：点击切换黄色桌面便签显隐、✕ 删除、右键菜单（删除便签 / 隐藏外框）</summary>
    private void WireStickyRow(PanelItem item, StickyNote note, FrameworkElement row, Button delete)
    {
        var noteMenu = new ContextMenu();
        var deleteNoteItem = new MenuItem { Header = Framework.Lang.T("common.delete") };
        deleteNoteItem.Click += (_, _) => RemoveStickyNote(item, note);
        noteMenu.Items.Add(deleteNoteItem);
        // ― + 卡片视觉快捷（#470 统一形状）
        noteMenu.Items.Add(new Separator());
        noteMenu.Items.Add(BuildHideFrameMenuItem(item));
        noteMenu.Items.Add(BuildPinMenuItem(item));
        row.ContextMenu = noteMenu;

        // 点整行 = 切换黄色桌面便签的显隐（issue #300 交互调整：不再打开深色编辑浮窗，
        // 编辑改在黄色便签内进行）。与 ✕ 同点：Handled 防止点删除时冒泡触发行切换
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            ToggleStickyWindow(note);
        };

        delete.Click += (_, e) =>
        {
            RemoveStickyNote(item, note);
            e.Handled = true;
        };
    }

    /// <summary>宿主侧栏窗口（便签钉出落位用，#464）。</summary>
    private Window? OwnerWindow() => CardCtx.MainWindow ?? Window.GetWindow(this);

    /// <summary>点击侧栏便签项：钉选项＝切换显隐（#490，收起即撤高亮）；非钉选项＝只弹窗不收起（peek，再点仅置前）、且永不高亮（#490 后续）。均不改钉选态。</summary>
    private void ToggleStickyWindow(StickyNote note)
    {
        var open = Services.StickyDesktopService.IsOpen(note.Id);
        if (open && note.Pinned) { Services.StickyDesktopService.Close(note.Id); note.DeskClosed = true; }   // 钉选且显示中：收起（记录已关闭→抑制开机恢复，#486）
        else if (open) Services.StickyDesktopService.Activate(note.Id);   // 非钉选但显示中（peek）：再点仅置前不收起（无高亮时收起会让侧栏无从判断状态）
        else { Services.StickyDesktopService.Open(note, () => CardCtx.ConfigManager?.Save(), () => CloseStickyDesk(note), OwnerWindow(), activate: true); note.DeskClosed = false; }   // 未显示：弹出并置为焦点便签（#480）
        CardCtx.ConfigManager?.Save();
    }

    /// <summary>用户在桌面悬浮窗内点 ✕ 关窗的回调：**不改钉选态**（#486），只记录 DeskClosed 并落盘；焦点圈由 ActiveChanged 事件自动撤除，无需整卡重绘。</summary>
    private void CloseStickyDesk(StickyNote note)
    {
        note.DeskClosed = true;
        CardCtx.ConfigManager?.Save();
    }

    private void RemoveStickyNote(PanelItem item, StickyNote note)
    {
        Services.StickyDesktopService.Close(note.Id);   // 便签删除前先关掉它的桌面悬浮窗（issue #300）
        item.StickyNotes?.RemoveAll(n => n.Id == note.Id);
        CardCtx.ConfigManager?.Save();
        RefreshSinglePanel(item);
    }

    /// <summary>
    /// 新建便签：直接弹出黄色桌面便签供编辑（默认**不钉选**，#486 —— 要常驻/高亮需自己点图钉；与点击已有项同一形态，不再走深色编辑浮窗）。
    /// 不立即入库：首次出现内容时才正式插入列表（沿用旧「空的新便签不留下」语义）；若输入后在防抖落盘前就关窗，
    /// 由 unpinned 回调兜底补入库，避免丢字。关窗时仍为空 → 从未入库，直接丢弃。
    /// </summary>
    private void AddStickyNote(PanelItem item)
    {
        item.StickyNotes ??= new List<StickyNote>();
        var notes = item.StickyNotes;   // 非空局部引用：闭包捕获它，避免可空解引用
        var note = new StickyNote();   // 新建默认不 pin（#486）：仅临时弹出供编辑，要常驻/高亮需自己点图钉
        var committed = false;

        // 入库只做一次：插入列表头（与旧 onCommitNew 的 Insert(0, n) 同位置）
        void Commit()
        {
            if (committed) return;
            committed = true;
            notes.Insert(0, note);
        }

        Services.StickyDesktopService.Open(note,
            persist: () =>
            {
                // 黄色便签编辑区防抖落盘：首次有内容即入库并定向重建本卡（新行入列后 Open 幂等，改由通用回调接管）
                if (!string.IsNullOrWhiteSpace(note.Content)) { Commit(); RefreshSinglePanel(item); }
                CardCtx.ConfigManager?.Save();
            },
            unpinned: () =>
            {
                // 关窗兜底：有内容但防抖未触发就关窗 → 补入库并记录已关窗；确为空 → 丢弃（从未入库，无需清理）
                if (string.IsNullOrWhiteSpace(note.Content)) return;
                Commit();
                note.DeskClosed = true;   // 关窗即记录不被开机恢复（#486）；新建本就未 pin
                CardCtx.ConfigManager?.Save();
                RefreshSinglePanel(item);
            },
            owner: OwnerWindow(), activate: true);   // 新建窗未钉选（不置顶），须 Activate 置前，否则 ShowActivated=false 会开在前景窗后面
    }
}
