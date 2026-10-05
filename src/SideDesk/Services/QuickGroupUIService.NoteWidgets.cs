using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.UI.Yaml;

namespace SideDesk.Services;

/// <summary>
/// 笔记类卡片（记事）的 widget 构建（2026-10-05 自 QuickGroupUIService.WidgetBuilding.cs 拆出，ADR-0011）。
/// 便签的列表项实现仍在 WidgetBuilding 里（本批只搬记事，避免无谓地搅动存量代码）；
/// 取色助手 ParseBrush 便签/记事两处共用，随本分片一起走。
/// </summary>
public partial class QuickGroupUIService
{
        /// <summary>解析 #RRGGBB 颜色串为画刷（调用点均为固定字面量；解析失败退回透明）。
        /// 便签与记事两个列表共用，故随本分片（笔记类卡片）一起走。</summary>
        private static Brush ParseBrush(string hex) =>
            new BrushConverter().ConvertFrom(hex) as Brush ?? Brushes.Transparent;

        private FrameworkElement BuildDeskNotesModule(PanelItem panel, string groupId)
        {
            if (panel.DeskNotes == null)
            {
                panel.DeskNotes = new List<DeskNote>();
            }

            var container = new StackPanel();

            var addBtn = new Button
            {
                Content = Framework.Lang.T("notes.addNote"),
                Height = 28,
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand
            };
            addBtn.Click += (s, e) =>
            {
                var note = new DeskNote();
                panel.DeskNotes.Insert(0, note);
                QuickGroupManager.Save();
                LoadGroups();
            };
            container.Children.Add(addBtn);

            foreach (var note in panel.DeskNotes)
            {
                container.Children.Add(BuildDeskNoteItem(note, panel));
            }

            return WrapWithThemeBackground(container);
        }

        private FrameworkElement BuildDeskNoteItem(DeskNote note, PanelItem panel)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };

            var delBtn = new Button
            {
                Content = "×",
                Width = 20,
                Height = 20,
                FontSize = UiTokens.Font("bodyPlus", 14),
                Background = Brushes.Transparent,
                Foreground = ParseBrush("#FF6B6B"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            row.Children.Add(delBtn);

            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = string.IsNullOrEmpty(note.Content) ? Framework.Lang.T("sticky.empty") : note.Content,
                Foreground = ParseBrush("#CCCCCC"),
                FontSize = UiTokens.Font("small", 11),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 200,
                ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
            };
            row.Children.Add(textBlock);

            delBtn.Click += (s, e) =>
            {
                panel.DeskNotes?.RemoveAll(n => n.Id == note.Id);
                QuickGroupManager.Save();
                LoadGroups();
                e.Handled = true;
            };

            return row;
        }
}
