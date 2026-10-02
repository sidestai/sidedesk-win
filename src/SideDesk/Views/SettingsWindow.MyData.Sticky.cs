using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.Controls;
using SideDesk.Models;

namespace SideDesk
{
    /// <summary>
    /// 「我的数据 - 便签」详情分片（#155：搜索）。从 SettingsWindow.MyData.cs 拆出：
    /// 加搜索框会让那个文件变长，而 check-ui-decoupling.ps1 对 ≥500 行文件是**只减不增**——
    /// 整块搬出来既装得下新功能，又让原文件净减。
    ///
    /// <para><b>为什么搜索放在这一处</b>：这里是唯一一张把所有面板的便签拉平的清单（侧栏里便签
    /// 分散在各卡片、每行只有 22px，塞不进搜索框）。痛点"便签多了只能逐条翻找"正对应这张表。</para>
    ///
    /// <para><b>搜索框不随列表重建</b>：列表每次刷新都 Clear 重加，搜索框若混在里面会被一起重建，
    /// 输入一半就被清空。所以搜索框与列表分格放，刷新只动列表格。</para>
    ///
    /// <para><b>皮肤纪律</b>：搬过来的既有代码原本用 <c>FindResource</c> 快照与硬编码字号，
    /// 落到新文件会撞 check-theme-coupling 的「单文件不新增耦合」，故一并改成
    /// <c>SetResourceReference</c> + 字号令牌（12→FontSizeSmallPlus、11→FontSizeSmall，视觉等价）。</para>
    /// </summary>
    public partial class SettingsWindow
    {
        /// <summary>便签编辑浮窗（与侧边栏共用 StickyNotePanel，设置窗口内单例复用）</summary>
        private StickyNotePanel? _myDataStickyEditor;

        /// <summary>便签搜索框（详情窗生命周期内复用，刷新列表不动它）</summary>
        private StickyNoteSearchBox? _myDataStickySearch;

        private async void ShowStickyDetail()
        {
            var win = CreateMyDataDetailWindow(Framework.Lang.T("sticky.detailsTitle"), out var content);

            // 搜索框与列表分格：列表刷新只 Clear 列表格，搜索框（含输入焦点）不受影响
            var host = new Grid();
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var search = new StickyNoteSearchBox { Margin = new Thickness(10, 8, 10, 4) };
            _myDataStickySearch = search;
            Grid.SetRow(search, 0);
            host.Children.Add(search);

            var listPanel = new StackPanel();
            Grid.SetRow(listPanel, 1);
            host.Children.Add(listPanel);

            content.Children.Add(host);
            win.Show();

            var notes = new List<(StickyNote Note, PanelItem Panel, string Location)>();
            WalkPanels((w, p) =>
            {
                if (p.StickyNotes == null) return;
                foreach (var n in p.StickyNotes) notes.Add((n, p, PanelLocation(w, p)));
            });

            var ctx = await LoadOwnershipAsync(notes.Select(x => x.Panel.ServerId));

            void RenderList()
            {
                listPanel.Children.Clear();
                var keyword = search.Keyword;

                var matched = notes
                    .Where(x => StickyNoteSearch.Matches(x.Note, keyword))
                    .OrderByDescending(x => x.Note.UpdatedAt)
                    .ToList();

                if (matched.Count == 0)
                {
                    // 两种空要分开说：本来就没有便签 vs 搜不到（不说清楚用户会以为数据丢了）
                    listPanel.Children.Add(DetailTip(keyword != null
                        ? Framework.Lang.T("sticky.searchNoMatch")
                        : Framework.Lang.T("settings.noStickyNotesAdd")));
                    return;
                }

                foreach (var entry in matched)
                {
                    var (note, panel, loc) = entry;

                    var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };

                    var preview = new Emoji.Wpf.TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                    preview.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMain");
                    preview.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmallPlus");
                    // 命中片段高亮（无关键词时走普通 Text，保住 emoji 渲染路径）
                    StickyNoteSearchBox.ApplyHighlight(preview, note.Preview, keyword);
                    texts.Children.Add(preview);

                    var meta = new Emoji.Wpf.TextBlock
                    {
                        Text = Framework.Lang.TF("settings.itemUpdatedSummary", loc, OwnershipText(panel, ctx), note.UpdatedAt),
                        Margin = new Thickness(0, 2, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    meta.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMuted");
                    meta.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmall");
                    texts.Children.Add(meta);

                    var delBtn = new Button
                    {
                        Content = Framework.Lang.T("common.delete"),
                        Padding = new Thickness(8, 2, 8, 2),
                        Margin = new Thickness(8, 0, 0, 0),
                        Cursor = Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    delBtn.SetResourceReference(FrameworkElement.StyleProperty, "StandardButtonStyle");
                    delBtn.Click += (s, e) =>
                    {
                        if (MessageBox.Show(Framework.Lang.TF("sticky.deleteNoteConfirm", note.Preview), Framework.Lang.T("common.notice"),
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                        panel.StickyNotes?.RemoveAll(n => n.Id == note.Id);
                        notes.Remove(entry);
                        _app.WindowConfigs.Save();
                        UpdateMyDataCards();
                        RenderList();
                    };

                    var grid = new Grid { Cursor = Cursors.Hand };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(texts, 0);
                    Grid.SetColumn(delBtn, 1);
                    grid.Children.Add(texts);
                    grid.Children.Add(delBtn);

                    // 点击行打开便签编辑浮窗（查看/编辑，保存后回写并刷新列表）
                    grid.MouseLeftButtonUp += (s, e) =>
                    {
                        if (e.Handled) return;
                        OpenMyDataStickyEditor(win, note, () =>
                        {
                            note.UpdatedAt = DateTime.Now;
                            _app.WindowConfigs.Save();
                            UpdateMyDataCards();
                            RenderList();
                        });
                    };

                    var row = new Border
                    {
                        Padding = new Thickness(10, 8, 10, 8),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        ToolTip = note.Content.Length > 500 ? note.Content.Substring(0, 500) + "…" : note.Content,
                        Child = grid
                    };
                    row.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");
                    listPanel.Children.Add(row);
                }
            }

            search.KeywordChanged += _ => RenderList();
            RenderList();
        }

        /// <summary>从「我的数据-便签」打开便签编辑浮窗：紧贴详情窗口右侧弹出</summary>
        private void OpenMyDataStickyEditor(Window ownerWin, StickyNote note, Action onSaved)
        {
            _myDataStickyEditor ??= new StickyNotePanel();
            _myDataStickyEditor.Show(ownerWin,
                ownerWin.Left + ownerWin.ActualWidth, ownerWin.Top, 420, ownerWin.ActualHeight,
                note, onSaved);
        }
    }
}
