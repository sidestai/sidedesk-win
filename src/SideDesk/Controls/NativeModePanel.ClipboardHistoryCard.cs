using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「剪贴板历史」卡片的宿主侧（[UI-2] #72 Stage 4e 第七批）：构建声明式卡片
/// （<c>resources/ui/cards/clipboard-history.yaml</c>）+ 宿主自绘节点 <see cref="ClipboardHistoryNode"/>。
///
/// <para><b>列表刷新不重绘整卡</b>：历史来自全局 <see cref="ClipboardService"/>，复制很频繁 —— 服务事件到达时
/// 只调节点**原地重建**（见主文件的 <c>RefreshClipboardHistoryUI</c> → <c>board.Rebuild</c>）并重挂行行为；
/// 整卡重绘会让每次复制都付一次全面板重建的代价。</para>
///
/// <para><b>共享界面留主文件</b>：历史侧边弹窗（<c>ShowClipboardHistoryPopup</c>）同时被本卡标题栏按钮与
/// 工具栏入口使用；服务启动（<c>EnsureClipboardServiceStarted</c>）同样跨界面复用 —— 两者都不是单卡职责。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片不引用宿主的私有状态名，也不直接取
/// 剪贴板服务单例（删除动作走宿主的 <c>RemoveClipboardHistoryEntry</c>）；已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。</para>
/// </summary>
public partial class NativeModePanel
{
    /// <summary>本卡的节点实例（原地重建用）；卡片被重绘时由新实例覆盖。</summary>
    private ClipboardHistoryNode? _clipboardHistoryBoard;

    private UIElement BuildClipboardHistoryCard(PanelItem item)
    {
        // 初始化/复用剪贴板监控服务（跨界面共享，实现在主文件）
        EnsureClipboardServiceStarted();

        var view = UiCardHost.Build("clipboard-history", new ClipboardHistorySource(), null, out var reason);
        var module = CreateModuleControl(Framework.Lang.T("nativePanel.clipboardHistory"), item);

        if (view == null)
        {
            module.SetContent(DeclFailedTip("clipboard-history", reason));
            return module;
        }

        var board = (ClipboardHistoryNode)((FrameworkElement)view.Element).Tag;
        _clipboardHistoryBoard = board;
        RefreshClipboardHistoryUI();   // 首帧渲染 + 行接线（同一份代码服务后续的服务事件刷新）

        // 标题栏右侧：历史弹窗按钮（点击弹出侧边 popup，列出最近 50 条）—— 按钮视觉走 token 取用点
        var expandBtn = new Button
        {
            Content = "⤢",
            FontSize = UiTokens.Font("smallPlus"),
            Padding = new Thickness(4, 0, 4, 0),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Framework.Lang.T("nativePanel.viewRecentClipboardHistory")
        };
        UiTokens.SetBrush(expandBtn, Control.ForegroundProperty, "text.muted");
        expandBtn.Click += (_, _) => ShowClipboardHistoryPopup(expandBtn);
        DockPanel.SetDock(expandBtn, Dock.Right);
        module.Header.Children.Add(expandBtn);

        module.SetContent(view.Element);
        return module;
    }

    /// <summary>一行历史记录的宿主行为：点击/按钮复制、右键从历史删除、拖拽到收藏卡</summary>
    private void WireClipboardHistoryRow(ClipboardEntry entry,
        (FrameworkElement Row, Button Copy, ClipboardEntry Entry) row)
    {
        // 右键菜单：删除该条记录（服务是单例，不触碰宿主私有字段）。
        // 单业务项是刻意的（#470）：本行宿主复用于卡片与侧边弹窗，弹窗场景无卡片视觉快捷可挂
        var histMenu = new ContextMenu();
        var histDelItem = new MenuItem { Header = Framework.Lang.T("common.delete") };
        histDelItem.Click += (_, _) => RemoveClipboardHistoryEntry(entry);
        histMenu.Items.Add(histDelItem);
        row.Row.ContextMenu = histMenu;

        var text = entry.Text;
        var filePaths = entry.FilePaths;
        var contentType = entry.ContentType;

        void DoCopy()
        {
            try
            {
                if (contentType == ClipboardContentType.File && filePaths != null && filePaths.Count > 0)
                {
                    var sc = new System.Collections.Specialized.StringCollection();
                    sc.AddRange(filePaths.ToArray());
                    Clipboard.SetFileDropList(sc);
                }
                else
                {
                    Clipboard.SetText(text);
                }
            }
            catch { }
        }

        row.Copy.Click += (_, e) => { DoCopy(); e.Handled = true; };
        row.Row.MouseLeftButtonUp += (_, e) => { if (!e.Handled) DoCopy(); };

        // 拖拽到「剪贴板收藏」卡片：按住移动超过系统阈值才发起拖拽（单击仍是复制）
        Point? dragStart = null;
        row.Row.MouseLeftButtonDown += (_, e) => { dragStart = e.GetPosition(null); };
        row.Row.MouseMove += (_, e) =>
        {
            if (dragStart == null || e.LeftButton != MouseButtonState.Pressed) return;
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - dragStart.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pos.Y - dragStart.Value.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragStart = null;
            var data = new DataObject();
            data.SetData(ClipboardDragFormat, entry);
            data.SetText(entry.Text);
            DragDrop.DoDragDrop(row.Row, data, DragDropEffects.Copy);
        };
    }
}
