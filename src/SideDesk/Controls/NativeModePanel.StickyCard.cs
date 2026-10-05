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
/// 「便签」卡片的宿主侧（[UI-2] #72 Stage 4e 批次）：构建声明式卡片
/// （<c>resources/ui/cards/sticky-notes.yaml</c>）+ 宿主自绘节点 <see cref="StickyBoardNode"/>。
///
/// <para><b>混合形态</b>（同 signal-light / image-carousel）：行视觉与 hover 显隐在节点里；
/// 每行的点击打开编辑器、✕ 删除、右键菜单需要浮窗与配置保存，全在宿主 —— 宿主按位置
/// <c>Rows[i] ↔ 排序后第 i 条便签</c> 接线（节点与宿主同走 <see cref="StickyNoteSource.Ordered"/>，
/// 排序口径只有一份）。</para>
///
/// <para><b>与旧实现的一处差异（有意）</b>：旧的删除/保存回调走 <c>RefreshPanelStickyNotes</c>
/// 局部重建行，迁后走宿主的 <see cref="NativeModePanel.RenderPanels"/> 全量重绘 —— 与番茄钟
/// 阶段结束处理同一口径（整卡重绘是既有机制），语义等价且少一条局部刷新路径。</para>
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
            WireStickyRow(item, ordered[i], board.Rows[i].Row, board.Rows[i].Delete, board.Rows[i].Pin);

        // 启动/重绘恢复钉选（issue #300）：对所有已钉选便签重开桌面悬浮窗。
        // Open 幂等（已开只刷新回调与内容），故每次 RenderPanels 无脑重放也安全。
        foreach (var n in ordered)
            if (n.Pinned)
                Services.StickyDesktopService.Open(n, () => CardCtx.ConfigManager?.Save(), () => UnpinSticky(n));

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

        // 场景预热（Tier 1，见 Services/UiWarmup）：便签列表已经摆在用户眼前 → 大概率马上点开一条，
        // 用空闲优先级把预览宿主的初始化（实测 629-1046ms，主要是拉浏览器渲染进程）先做掉。
        // 登记动作也在这里：只有真的用到便签功能才预热，没这个卡片的用户不付代价
        Services.UiWarmup.RegisterScene("notes.preview", () =>
        {
            var owner = CardCtx.MainWindow;
            return owner != null ? GetStickyFlyout().WarmupAsync(owner) : Task.CompletedTask;
        });
        Services.UiWarmup.TriggerScene("notes.preview", Dispatcher);

        return WrapWidget(Framework.Lang.T("nativePanel.stickyNotes"), content, item,
            CardCtx.IsEditMode ? null : () => AddStickyNote(item));
    }

    /// <summary>一行便签的宿主行为：点击打开编辑器、✕ 删除、钉选切换、右键菜单（删除便签 / 隐藏外框）</summary>
    private void WireStickyRow(PanelItem item, StickyNote note, FrameworkElement row, Button delete, Button pin)
    {
        var noteMenu = new ContextMenu();
        var deleteNoteItem = new MenuItem { Header = Framework.Lang.T("common.deleteStickyNote") };
        deleteNoteItem.Click += (_, _) => RemoveStickyNote(item, note);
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
            if (e.Handled) return;   // ✕ 已处理时不重复打开编辑器（旧实现同点）
            OpenStickyCardEditor(item, note);
        };

        delete.Click += (_, e) =>
        {
            RemoveStickyNote(item, note);
            e.Handled = true;
        };

        // 钉选切换（issue #300）：选中 → 桌面弹出黄色便签悬浮窗；取消 → 关闭。与 ✕ 同点：Handled 防冒泡开编辑器
        pin.Click += (_, e) =>
        {
            ToggleStickyPin(note);
            e.Handled = true;
        };
    }

    /// <summary>切换某便签的钉选态：开/关桌面悬浮窗并落盘，整卡重绘以刷新切换按钮视觉。</summary>
    private void ToggleStickyPin(StickyNote note)
    {
        note.Pinned = !note.Pinned;
        if (note.Pinned)
            Services.StickyDesktopService.Open(note, () => CardCtx.ConfigManager?.Save(), () => UnpinSticky(note));
        else
            Services.StickyDesktopService.Close(note.Id);
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }

    /// <summary>用户在桌面悬浮窗内点 ✕ 关窗的回调：取消钉选、落盘、整卡重绘（同步切换按钮视觉）。</summary>
    private void UnpinSticky(StickyNote note)
    {
        note.Pinned = false;
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }

    private void RemoveStickyNote(PanelItem item, StickyNote note)
    {
        Services.StickyDesktopService.Close(note.Id);   // 便签删除前先关掉它的桌面悬浮窗（issue #300）
        item.StickyNotes?.RemoveAll(n => n.Id == note.Id);
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }

    /// <summary>新建便签：不立即写入存储，输入内容或显式保存时才正式提交（避免留下空便签）</summary>
    private void AddStickyNote(PanelItem item)
    {
        item.StickyNotes ??= new List<StickyNote>();
        var notes = item.StickyNotes;   // 非空局部引用：闭包捕获它，避免可空解引用
        OpenStickyCardEditor(item, new StickyNote(), onCommitNew: n => notes.Insert(0, n));
    }

    /// <summary>打开便签编辑浮窗（贴着侧边栏弹出）；保存后整卡重绘</summary>
    private void OpenStickyCardEditor(PanelItem item, StickyNote note, Action<StickyNote>? onCommitNew = null)
    {
        var owner = CardCtx.MainWindow;
        if (owner == null) return;

        // 便签浮窗贴着本侧边栏弹出（左停靠弹右侧、右停靠弹左侧），弹窗宽度 420
        var flyout = GetStickyFlyout();
        double noteLeft = owner.GetFlyoutLeft(420);

        flyout.Show(owner,
            noteLeft,
            owner.Top, 300, owner.Height,
            note, () =>
            {
                note.UpdatedAt = DateTime.Now;
                CardCtx.ConfigManager?.Save();
                RenderPanels();   // 旧实现的局部 RefreshPanelStickyNotes → 整卡重绘（见类注释）
            },
            onCommitNew);
    }
}
