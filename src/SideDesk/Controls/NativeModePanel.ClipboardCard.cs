using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.Services;   // ClipboardEntry（剪贴板历史条目，拖拽收藏时用）
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「剪贴板收藏」卡片的宿主侧（[UI-2] #72 Stage 4e 批次）：构建声明式卡片
/// （<c>resources/ui/cards/clipboard.yaml</c>）+ 宿主自绘节点 <see cref="ClipboardBoardNode"/>。
///
/// <para><b>混合形态</b>（同便签 / 待办）：行视觉与 hover 显隐在节点里；写入剪贴板、粘贴到进入侧边栏前的
/// 前台窗口、删除落库、右键菜单，以及「从历史弹窗拖条目进来」全在宿主 —— 按位置
/// <c>Rows[i] ↔ 排序后第 i 条</c> 接线（排序口径 <see cref="ClipboardSource.Ordered"/> 两端共用）。</para>
///
/// <para><b>悬停捕获</b>：宿主另在每行挂一个 <c>MouseEnter</c> 调 <c>CaptureExternalForeground()</c> ——
/// 点击侧边栏会抢焦点，粘贴目标必须在激活前记下；它与节点的 hover 显隐是两个互不干扰的处理器。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片未引用宿主的私有状态名，但已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。粘贴、焦点捕获、拾取对话框仍在主文件（前者是系统级交互，
/// 后两者跨卡复用）。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildClipboardCard(PanelItem item)
    {
        item.ClipboardItems ??= new List<ClipboardSavedItem>();

        var source = new ClipboardSource(item, CardCtx.IsEditMode);
        var view = UiCardHost.Build("clipboard", source, null, out var reason);

        UIElement content;
        if (view == null)
        {
            content = DeclFailedTip("clipboard", reason);
        }
        else
        {
            var board = (ClipboardBoardNode)((FrameworkElement)view.Element).Tag;
            var ordered = ClipboardSource.Ordered(item);

            // 宿主 Wire：位置对应是节点契约（Rows[i] ↔ ordered[i]）
            for (var i = 0; i < board.Rows.Count && i < ordered.Count; i++)
                WireClipboardRow(item, ordered[i], board.Rows[i]);

            content = view.Element;

            // 空列表提示：点击直接弹出拾取对话框
            if (ordered.Count == 0)
            {
                var stack = new StackPanel();
                stack.Children.Add(content);
                stack.Children.Add(BuildEmptyAddTip(
                    Framework.Lang.T("nativePanel.noFavoritesClickTo"), () => ShowClipboardPickDialog(item)));
                content = stack;
            }
        }

        var module = WrapWidget(Framework.Lang.T("nativePanel.clipboardFavorites"), content, item,
            () => ShowClipboardPickDialog(item));

        // 拖拽收藏：从剪贴板历史弹窗拖条目到本卡片即添加收藏
        module.AllowDrop = true;
        module.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(ClipboardDragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        module.Drop += (_, e) =>
        {
            if (e.Data.GetData(ClipboardDragFormat) is ClipboardEntry entry)
            {
                AddClipboardFavoriteFromEntry(item, entry);
                e.Handled = true;
            }
        };
        return module;
    }

    /// <summary>一行收藏的宿主行为：整行点击粘贴、复制按钮、删除按钮、右键菜单（删除 / 隐藏外框）</summary>
    private void WireClipboardRow(PanelItem item, ClipboardSavedItem clip,
        (FrameworkElement Row, Button Copy, Button Delete) row)
    {
        // 悬停先记录外部前台窗口（点击侧边栏会抢焦点，粘贴目标须在激活前捕获）
        row.Row.MouseEnter += (_, _) => CaptureExternalForeground();

        // 点击整行：粘贴到进入侧边栏前的前台窗口焦点位置（按钮点击已标记 Handled，不会误触）
        row.Row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            PasteFavoriteToForeground(clip.Content, clip.ContentType);
        };

        row.Copy.Click += (_, e) => { CopyFavorite(clip); e.Handled = true; };
        row.Delete.Click += (_, e) => { RemoveClipboardFavorite(item, clip); e.Handled = true; };

        var menu = new ContextMenu();
        var del = new MenuItem { Header = Framework.Lang.T("common.delete") };
        del.Click += (_, _) => RemoveClipboardFavorite(item, clip);
        menu.Items.Add(del);

        var hideMi = new MenuItem
        {
            Header = Framework.Lang.T("common.hideModuleFrame"),
            IsCheckable = true,
            IsChecked = item.HideFrame
        };
        hideMi.Click += (_, _) =>
        {
            item.HideFrame = hideMi.IsChecked;
            CardCtx.ConfigManager?.Save();
            RenderPanels();
        };
        menu.Items.Add(hideMi);
        row.Row.ContextMenu = menu;
    }

    /// <summary>复制按钮：文本写剪贴板；文件类型（多行路径）写 FileDropList —— 逐项同旧实现</summary>
    private static void CopyFavorite(ClipboardSavedItem clip)
    {
        try
        {
            if (clip.ContentType == "File" && clip.Content.Contains('\n'))
            {
                var sc = new System.Collections.Specialized.StringCollection();
                sc.AddRange(clip.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                Clipboard.SetFileDropList(sc);
            }
            else
            {
                Clipboard.SetText(clip.Content);
            }
        }
        catch { }
    }

    private void RemoveClipboardFavorite(PanelItem item, ClipboardSavedItem clip)
    {
        item.ClipboardItems?.RemoveAll(c => c.Id == clip.Id);
        CardCtx.ConfigManager?.Save();
        RenderPanels();
    }
}
