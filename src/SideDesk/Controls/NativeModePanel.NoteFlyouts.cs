using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.Services;

namespace SideDesk.Controls;

/// <summary>
/// 便签 / 记事两个笔记编辑器浮窗的宿主侧（2026-10-05 自 NativeModePanel.xaml.cs 拆出，ADR-0011）。
/// 两块同构：行视觉在各自的分片里，浮窗实例懒建、卡片分片与旧列表两处共用。
/// </summary>
public partial class NativeModePanel
{
        #region 便签

        private StickyNotePanel? _stickyNotePanelDialog;

        /// <summary>便签浮窗实例（卡片分片与全局便签列表两处共用；懒建）——分片经它取用，不触碰本字段</summary>
        internal StickyNotePanel GetStickyFlyout()
        {
            _stickyNotePanelDialog ??= new StickyNotePanel();
            return _stickyNotePanelDialog;
        }

        private void RefreshStickyNotesInto(StackPanel container)
        {
            container.Children.Clear();
            var notes = Composition.AppContainer.Resolve<StickyNoteService>().GetAll();
            foreach (var note in notes)
            {
                container.Children.Add(BuildStickyNoteItem(note, container));
            }
            if (notes.Count == 0)
            {
                var empty = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noStickyNotes"),
                    FontSize = UiTokens.Font("small", 11),
                    Margin = new Thickness(4)
                };
                UiTokens.SetBrush(empty, TextBlock.ForegroundProperty, "text.muted");
                container.Children.Add(empty);
            }
        }

        private UIElement BuildStickyNoteItem(StickyNote note, StackPanel container)
        {
            var row = new DockPanel
            {
                Margin = new Thickness(2, 1, 2, 1),
                Cursor = Cursors.Hand,
                Height = 22
            };

            // 删除按钮
            var delBtn = new Button
            {
                Content = "✕", Width = 18, Height = 18,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), FontSize = FS(10),
                Padding = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("common.delete"), Visibility = Visibility.Collapsed
            };
            UiTokens.SetBrush(delBtn, Control.ForegroundProperty, "text.muted");
            DockPanel.SetDock(delBtn, Dock.Right);
            row.Children.Add(delBtn);

            if (_isEditMode)
            {
                row.MouseEnter += (s, e) => delBtn.Visibility = Visibility.Visible;
                row.MouseLeave += (s, e) => delBtn.Visibility = Visibility.Collapsed;
            }

            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = note.Preview, FontSize = UiTokens.Font("small", 11),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
            };
            UiTokens.SetBrush(textBlock, TextBlock.ForegroundProperty, "text.main");
            row.Children.Add(textBlock);

            // 点击打开编辑
            string noteId = note.Id;
            row.MouseLeftButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                OpenStickyNoteEditor(noteId, container);
            };

            delBtn.Click += (s, e) =>
            {
                Composition.AppContainer.Resolve<StickyNoteService>().Delete(noteId);
                RefreshStickyNotesInto(container);
                e.Handled = true;
            };

            return row;
        }

        private void OpenStickyNoteEditor(string noteId, StackPanel container)
        {
            var note = Composition.AppContainer.Resolve<StickyNoteService>().GetById(noteId);
            if (note == null) return;

            var flyout = GetStickyFlyout();

            if (_mainWindow != null)
            {
                // 便签浮窗贴着本侧边栏弹出（左停靠弹右侧、右停靠弹左侧），弹窗宽度 420
                double noteLeft = _mainWindow.GetFlyoutLeft(420);

                flyout.Show(_mainWindow,
                    noteLeft,
                    _mainWindow.Top, 300, _mainWindow.Height,
                    note, () => RefreshStickyNotesInto(container));
            }
        }

        #endregion

        #region 记事

        private DeskNotePanel? _deskNotePanelDialog;

        /// <summary>记事浮窗实例（懒建）</summary>
        internal DeskNotePanel GetDeskNoteFlyout()
        {
            _deskNotePanelDialog ??= new DeskNotePanel();
            return _deskNotePanelDialog;
        }

        #endregion

}
