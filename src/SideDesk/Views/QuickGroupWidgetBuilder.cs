using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;

namespace SideDesk.Views;

/// <summary>
/// 快捷组控件构建器（#331：从 QuickGroupUIService.WidgetBuilding / NoteWidgets / Helpers 迁出）。
/// 所有外观走 <see cref="UiTokens"/> 语义名，保持新文件主题耦合额度为 0。
/// </summary>
internal sealed class QuickGroupWidgetBuilder(IQuickGroupWidgetHost host)
{
    // ---- 静态外观助手 ----

    internal static readonly Brush ActiveHighlightBorder = Brushes.Gold;

    /// <summary>解析 #RRGGBB 颜色串（解析失败退回透明）</summary>
    internal static Brush ParseBrush(string hex) =>
        new BrushConverter().ConvertFrom(hex) as Brush ?? Brushes.Transparent;

    /// <summary>拖拽排序指示条</summary>
    internal static Border CreateDragIndicator() => new()
    {
        Height = 3,
        Background = Brushes.DodgerBlue,
        Margin = new Thickness(0, 2, 0, 2),
        Visibility = Visibility.Collapsed,
        Tag = "__indicator__"
    };

    /// <summary>构建图标预览元素：路径显示提取的图标，其余显示 emoji 文本</summary>
    internal static FrameworkElement BuildIconPreview(string text)
    {
        if (FaviconService.IsPathIcon(text))
        {
            var src = FaviconService.LoadFileIcon(text);
            if (src != null)
                return new Image { Source = src, Width = 20, Height = 20, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            return new TextBlock { Text = "?", FontSize = UiTokens.Font("bodyPlus", 14), VerticalAlignment = VerticalAlignment.Center };
        }
        return new Emoji.Wpf.TextBlock { Text = text, FontSize = UiTokens.Font("large", 16), VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>为卡片容器应用主题背景色</summary>
    internal static void ApplyModuleBackground(Border border) =>
        UiTokens.SetBrush(border, Border.BackgroundProperty, "bg.input");

    /// <summary>为无 Background 属性的容器包一层主题背景 Border</summary>
    internal static Border WrapWithThemeBackground(FrameworkElement content)
    {
        var wrapper = new Border
        {
            CornerRadius = Services.ThemeTokens.Radius(4),
            Margin = new Thickness(0, 0, 0, 5),
            Padding = new Thickness(2),
            Child = content
        };
        UiTokens.SetBrush(wrapper, Border.BackgroundProperty, "bg.input");
        return wrapper;
    }

    // ---- 模块 Widget 构建 ----

    /// <summary>构建卡片 widget（便签、计时器等）；面板类型不受支持时返回 null</summary>
    internal FrameworkElement? BuildModuleWidget(PanelItem panel, string groupId) => panel.Type switch
    {
        PanelType.StickyNotes => BuildStickyNotesModule(panel, groupId),
        PanelType.Notes => BuildDeskNotesModule(panel, groupId),
        PanelType.Timer => BuildTimerModule(panel, groupId),
        PanelType.Countdown => BuildCountdownModule(panel, groupId),
        PanelType.Clipboard => BuildPlaceholderModule("nativePanel.clipboardFavorites"),
        PanelType.UsageStats => BuildPlaceholderModule("nativePanel.usageStatistics"),
        PanelType.AIChat => BuildPlaceholderModule("nativePanel.aiChat"),
        PanelType.SystemMonitor => BuildPlaceholderModule("nativePanel.systemInfo"),
        PanelType.FileArea => BuildPlaceholderModule("nativePanel.fileArea"),
        PanelType.DataDashboard => BuildPlaceholderModule("nativePanel.dataDashboard"),
        PanelType.Plugin => BuildPluginModule(panel, groupId),
        _ => null
    };

    private FrameworkElement BuildPlaceholderModule(string langKey) =>
        WrapWithThemeBackground(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T(langKey),
            Margin = new Thickness(8)
        }.Also(b => UiTokens.SetBrush(b, TextBlock.ForegroundProperty, "text.main")));

    private FrameworkElement BuildPluginModule(PanelItem panel, string groupId)
    {
        var pluginId = panel.PluginId;
        if (string.IsNullOrEmpty(pluginId))
            return WrapWithThemeBackground(new TextBlock { Text = Framework.Lang.T("nativePanel.noPluginSpecified"), Opacity = 0.6, Margin = new Thickness(8) });

        var loader = Composition.AppContainer.Resolve<SideDesk.Services.Plugins.PluginLoaderService>();
        var ui = loader.CreatePluginUI(pluginId);
        if (ui == null)
            return WrapWithThemeBackground(new TextBlock { Text = Framework.Lang.TF("market.pluginNotLoaded", pluginId), Opacity = 0.6, Margin = new Thickness(8) });

        var hostEl = ui as FrameworkElement ?? new ContentControl { Content = ui };
        return WrapWithThemeBackground(hostEl);
    }

    // ---- 便签 ----

    private FrameworkElement BuildStickyNotesModule(PanelItem panel, string groupId)
    {
        panel.StickyNotes ??= new List<StickyNote>();
        var container = new StackPanel();

        var addBtn = new Button
        {
            Content = Framework.Lang.T("nativePanel.addStickyNote"),
            Height = 28,
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand
        };
        addBtn.Click += (s, e) =>
        {
            panel.StickyNotes.Insert(0, new StickyNote());
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.LoadGroups();
        };
        container.Children.Add(addBtn);

        foreach (var note in panel.StickyNotes)
            container.Children.Add(BuildStickyNoteItem(note, panel));

        return WrapWithThemeBackground(container);
    }

    private FrameworkElement BuildStickyNoteItem(StickyNote note, PanelItem panel)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };

        var delBtn = new Button
        {
            Content = "×",
            Width = 20, Height = 20,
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
            Text = string.IsNullOrEmpty(note.Content) ? Framework.Lang.T("common.emptyNote") : note.Content,
            Foreground = ParseBrush("#CCCCCC"),
            FontSize = UiTokens.Font("small", 11),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 200,
            ToolTip = note.Content?.Length > 200 ? note.Content[..200] + "..." : note.Content
        };
        row.Children.Add(textBlock);

        delBtn.Click += (s, e) =>
        {
            panel.StickyNotes?.RemoveAll(n => n.Id == note.Id);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.LoadGroups();
            e.Handled = true;
        };
        return row;
    }

    // ---- 记事 ----

    private FrameworkElement BuildDeskNotesModule(PanelItem panel, string groupId)
    {
        panel.DeskNotes ??= new List<DeskNote>();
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
            panel.DeskNotes.Insert(0, new DeskNote());
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.LoadGroups();
        };
        container.Children.Add(addBtn);

        foreach (var note in panel.DeskNotes)
            container.Children.Add(BuildDeskNoteItem(note, panel));

        return WrapWithThemeBackground(container);
    }

    private FrameworkElement BuildDeskNoteItem(DeskNote note, PanelItem panel)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };

        var delBtn = new Button
        {
            Content = "×",
            Width = 20, Height = 20,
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
            ToolTip = note.Content?.Length > 200 ? note.Content[..200] + "..." : note.Content
        };
        row.Children.Add(textBlock);

        delBtn.Click += (s, e) =>
        {
            panel.DeskNotes?.RemoveAll(n => n.Id == note.Id);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.LoadGroups();
            e.Handled = true;
        };
        return row;
    }

    // ---- 计时器 ----

    private FrameworkElement BuildTimerModule(PanelItem panel, string groupId)
    {
        panel.TimerItems ??= new List<TimerItem>();
        var container = new StackPanel();

        if (!panel.SkipWrapper)
        {
            var addBtn = new Button
            {
                Content = Framework.Lang.T("nativePanel.addTimerButton"),
                Height = 28,
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand
            };
            addBtn.Click += (s, e) =>
            {
                panel.TimerItems.Add(new TimerItem());
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                host.LoadGroups();
            };
            container.Children.Add(addBtn);
        }

        if (panel.TimerItems.Count > 0)
        {
            var boardView = UI.Yaml.Nodes.TimerBoardNode.Create(panel.TimerItems, host.IsEditMode);
            var board = (UI.Yaml.Nodes.TimerBoardNode)((FrameworkElement)boardView).Tag;
            for (var i = 0; i < board.Rows.Count && i < panel.TimerItems.Count; i++)
                WireQuickTimerRow(panel, board.Rows[i]);
            container.Children.Add(boardView);
        }

        return WrapWithThemeBackground(container);
    }

    private static void StartTimerUpdate(TimerItem timer, TextBlock display)
    {
        var timerObj = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        timerObj.Tick += (s, e) =>
        {
            if (!timer.IsRunning) { timerObj.Stop(); return; }
            display.Text = UI.Yaml.Nodes.TimerBoardNode.FormatTimeSpan(timer.GetElapsed());
        };
        timerObj.Start();
    }

    private void WireQuickTimerRow(PanelItem panel,
        (FrameworkElement Card, TextBlock TimeDisplay, Button Toggle, Button Edit, TimerItem Timer) row)
    {
        var timer = row.Timer;
        if (timer.IsRunning)
            StartTimerUpdate(timer, row.TimeDisplay);

        row.Toggle.Click += (s, e) =>
        {
            if (!timer.IsRunning)
            {
                timer.IsRunning = true;
                timer.StartTime = DateTime.Now;
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                StartTimerUpdate(timer, row.TimeDisplay);
                UI.Yaml.Nodes.TimerBoardNode.ApplyToggleState(row.Toggle, running: true);
            }
            else
            {
                if (timer.StartTime.HasValue)
                    timer.ElapsedTime += (DateTime.Now - timer.StartTime.Value);
                timer.IsRunning = false;
                timer.StartTime = null;
                host.AccumulateToDailyRecord(timer);
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                host.LoadGroups();
            }
        };

        row.Edit.Click += (s, e) => host.ShowEditTimerDialog(timer, panel);
    }

    // ---- 倒计时 ----

    private FrameworkElement BuildCountdownModule(PanelItem panel, string groupId)
    {
        panel.CountdownItems ??= new List<CountdownItem>();
        var container = new StackPanel();

        if (panel.CountdownItems.Count == 0)
        {
            var emptyText = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.noCountdownsUseThe"),
                Opacity = 0.7,
                Margin = new Thickness(4),
                FontSize = UiTokens.Font("small", 11)
            };
            UiTokens.SetBrush(emptyText, TextBlock.ForegroundProperty, "text.muted");
            container.Children.Add(emptyText);
        }

        foreach (var cd in panel.CountdownItems)
        {
            var remaining = cd.GetRemaining();
            var status = cd.IsFinished ? Framework.Lang.T("nativePanel.overdue")
                : cd.IsRunning ? Framework.Lang.T("nativePanel.inProgress")
                : Framework.Lang.T("nativePanel.notStarted");
            var line = new Emoji.Wpf.TextBlock
            {
                Text = $"{cd.Name}  {(int)remaining.TotalHours:D2}:{remaining.Minutes:D2}:{remaining.Seconds:D2}  {status}",
                Margin = new Thickness(4, 2, 4, 2),
                FontSize = UiTokens.Font("body", 12)
            };
            UiTokens.SetBrush(line, TextBlock.ForegroundProperty, "text.main");
            container.Children.Add(line);
        }

        return WrapWithThemeBackground(container);
    }

    // ---- 快捷项按钮 ----

    /// <summary>构建快捷项按钮（含拖拽、右键菜单、图标自愈）</summary>
    internal FrameworkElement BuildItemButton(QuickItem item, string groupId, bool listMode = false, bool largeIcon = false, Action? afterClick = null)
    {
        var panel = new DockPanel { Margin = new Thickness(2), Tag = item.Id, VerticalAlignment = VerticalAlignment.Top };

        Brush bgBrush;
        if (string.IsNullOrEmpty(item.BackgroundColor))
            bgBrush = Brushes.Transparent;
        else
        {
            try { bgBrush = (SolidColorBrush)new BrushConverter().ConvertFrom(item.BackgroundColor)!; }
            catch { bgBrush = Brushes.SteelBlue; }
        }

        var btn = new Button
        {
            Padding = new Thickness(6, 4, 6, 4),
            Background = bgBrush,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            FontSize = UiTokens.Font("small", 11),
            AllowDrop = true
        };
        if (bgBrush == Brushes.Transparent)
            UiTokens.SetBrush(btn, Button.ForegroundProperty, "text.main");
        else
            UiTokens.SetBrush(btn, Button.ForegroundProperty, "text.itemButton");

        // 图标自愈预检
        string? programIconPath = null;
        bool scheduleProgramIconHeal = false;
        if (item.Type == "program" && (string.IsNullOrEmpty(item.Icon) || FaviconService.IsPathIcon(item.Icon)))
        {
            programIconPath = (!string.IsNullOrEmpty(item.Icon) && FaviconService.IsPathIcon(item.Icon)) ? item.Icon : item.Target;
            if (!string.IsNullOrEmpty(programIconPath) && FaviconService.LoadFileIcon(programIconPath) == null)
                scheduleProgramIconHeal = true;
            else
                programIconPath = null;
        }

        bool scheduleUrlIconHeal = false;
        if (item.Type == "url"
            && (item.Target ?? "").StartsWith("http", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(item.Icon) || FaviconService.IsPathIcon(item.Icon)))
        {
            if (string.IsNullOrEmpty(item.Icon) || FaviconService.LoadFileIcon(item.Icon) == null)
                scheduleUrlIconHeal = true;
        }

        if (largeIcon)
        {
            btn.Content = BuildLargeIconContent(item);
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.Padding = new Thickness(2, 6, 2, 4);
            btn.Background = Brushes.Transparent;
            UiTokens.SetBrush(btn, Button.ForegroundProperty, "text.main");
        }
        else
        {
            btn.Content = BuildItemContent(item, HorizontalAlignment.Left);
            if (listMode)
            {
                btn.HorizontalContentAlignment = HorizontalAlignment.Left;
                btn.Padding = new Thickness(6, 3, 6, 3);
            }
        }

        var roundedStyle = UiTokens.Style("button.quickItem");
        if (roundedStyle != null) btn.Style = roundedStyle;

        if (scheduleProgramIconHeal && programIconPath != null)
            HealProgramIconAsync(btn, item, programIconPath, largeIcon);
        if (scheduleUrlIconHeal)
            HealUrlIconAsync(btn, item, largeIcon);

        // 长按拖拽
        bool isDragging = false;
        Controls.LongPressDrag.Attach(btn, () =>
        {
            if (isDragging) return;
            isDragging = true;
            btn.Opacity = 0.65;
            try
            {
                var dragData = new DataObject("QuickItemId", item.Id);
                dragData.SetData("QuickItemGroupId", groupId);
                DragDrop.DoDragDrop(btn, dragData, DragDropEffects.Move);
            }
            finally { isDragging = false; btn.Opacity = 1; }
        });

        btn.DragEnter += (s, ev) =>
        {
            if (ev.Data.GetDataPresent("QuickItemId"))
            {
                ev.Effects = DragDropEffects.Move;
                btn.BorderBrush = ActiveHighlightBorder;
                ev.Handled = true;
            }
        };
        btn.DragLeave += (s, ev) =>
        {
            if (ev.Data.GetDataPresent("QuickItemId"))
            {
                RestoreItemBorder(btn);
                ev.Handled = true;
            }
        };
        btn.Drop += (s, ev) =>
        {
            RestoreItemBorder(btn);
            if (!ev.Data.GetDataPresent("QuickItemId")) return;
            ev.Handled = true;

            string draggedItemId = (string)ev.Data.GetData("QuickItemId");
            string sourceGroupId = (string)ev.Data.GetData("QuickItemGroupId");

            if (sourceGroupId == groupId)
            {
                var targetGroup = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == groupId);
                var items = targetGroup?.Items;
                if (items == null) return;
                var dragged = items.FirstOrDefault(i => i.Id == draggedItemId);
                if (dragged == null || dragged.Id == item.Id) return;

                int targetIdx = items.IndexOf(item);
                if (targetIdx < 0) return;
                var pos = ev.GetPosition(btn);
                bool singleColumn = targetGroup!.Columns <= 1 || listMode;
                bool after = singleColumn ? pos.Y > btn.ActualHeight / 2 : pos.X > btn.ActualWidth / 2;

                items.Remove(dragged);
                int idx2 = items.IndexOf(item);
                if (idx2 >= 0) items.Insert(after ? idx2 + 1 : idx2, dragged);
                else items.Add(dragged);

                Composition.AppContainer.Resolve<QuickGroupService>().ReindexItems(groupId);
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                host.LoadGroups();
                return;
            }

            var sourceGroup = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == sourceGroupId);
            var draggedItem = sourceGroup?.Items.FirstOrDefault(i => i.Id == draggedItemId);
            if (draggedItem == null) return;
            Composition.AppContainer.Resolve<QuickGroupService>().RemoveItem(sourceGroupId, draggedItemId);
            Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, draggedItem);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.LoadGroups();
        };

        btn.Click += (s, ev) => { host.OpenQuickItem(item); afterClick?.Invoke(); };

        // 置顶标记小圆点
        var pinDot = new System.Windows.Shapes.Ellipse
        {
            Width = 4, Height = 4,
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 4, 0),
            Visibility = item.AlwaysOnTop ? Visibility.Visible : Visibility.Collapsed
        };

        var grid = new Grid();
        grid.Children.Add(btn);
        grid.Children.Add(pinDot);
        panel.Children.Add(grid);

        host.RegisterItemButton(new ItemButtonRef { Item = item, Button = btn, BaseBackground = bgBrush });

        // 右键菜单
        var menu = new ContextMenu();
        var editItem = new MenuItem { Header = Framework.Lang.T("common.edit") };
        editItem.Click += (s, ev) => host.ShowEditItemDialog(item, groupId, btn);
        menu.Items.Add(editItem);

        var topmostItem = new MenuItem { Header = Framework.Lang.T("nativePanel.alwaysOnTop"), IsCheckable = true, IsChecked = item.AlwaysOnTop };
        topmostItem.Click += (s, ev) => { item.AlwaysOnTop = topmostItem.IsChecked; pinDot.Visibility = item.AlwaysOnTop ? Visibility.Visible : Visibility.Collapsed; host.ApplyTopmostIfPossible(item); Composition.AppContainer.Resolve<QuickGroupService>().Save(); };
        menu.Items.Add(topmostItem);

        var taskbarItem = new MenuItem { Header = Framework.Lang.T("common.showInTaskbar"), IsCheckable = true, IsChecked = item.ShowInTaskbar };
        taskbarItem.Click += (s, ev) => { item.ShowInTaskbar = taskbarItem.IsChecked; host.ApplyTaskbarVisibility(item); Composition.AppContainer.Resolve<QuickGroupService>().Save(); };
        menu.Items.Add(taskbarItem);

        var closeItem = new MenuItem { Header = Framework.Lang.T("common.closeWindow") };
        closeItem.Click += (s, ev) => host.CloseItemWindow(item);
        menu.Items.Add(closeItem);
        menu.Items.Add(new Separator());

        var delItem = new MenuItem { Header = Framework.Lang.T("common.delete") };
        delItem.Click += (s, ev) =>
        {
            Composition.AppContainer.Resolve<QuickGroupService>().RemoveItem(groupId, item.Id);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            host.RemoveItemButtons(item);
            (panel.Parent as UniformGrid)?.Children.Remove(panel);
            host.UpdateGroupTitleCount(groupId);
        };
        menu.Items.Add(delItem);

        menu.Opened += (s, ev) =>
        {
            topmostItem.IsChecked = item.AlwaysOnTop;
            taskbarItem.IsChecked = item.ShowInTaskbar;
            closeItem.IsEnabled = item.WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(item.WindowHandle);
        };
        btn.ContextMenu = menu;

        return panel;
    }

    /// <summary>拖拽结束后按真实高亮态恢复按钮边框</summary>
    private void RestoreItemBorder(Button btn)
    {
        var r = host.FindItemButtonRef(btn);
        btn.BorderBrush = (r != null && r.IsActive) ? ActiveHighlightBorder : Brushes.Transparent;
    }

    // ---- 项内容构建 ----

    /// <summary>大图标模式内容：纯大图标在上 + 名称在下</summary>
    internal object BuildLargeIconContent(QuickItem item)
    {
        BitmapSource? imgIcon = null;
        string? emojiIcon = null;
        if (!string.IsNullOrEmpty(item.Icon))
        {
            if (FaviconService.IsPathIcon(item.Icon)) imgIcon = FaviconService.LoadFileIcon(item.Icon);
            else emojiIcon = item.Icon;
        }
        if (imgIcon == null && emojiIcon == null && item.Type == "program")
            imgIcon = FaviconService.LoadFileIcon(item.Target);

        var panel = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Stretch };

        FrameworkElement iconEl;
        if (emojiIcon != null)
            iconEl = new Emoji.Wpf.TextBlock { Text = emojiIcon, FontSize = UiTokens.Font("largePlus", 34) };
        else if (imgIcon != null)
        {
            if (imgIcon.CanFreeze) imgIcon.Freeze();
            var rect = new System.Windows.Shapes.Rectangle
            {
                Fill = new DrawingBrush
                {
                    Drawing = new ImageDrawing(imgIcon, new Rect(0, 0, 1, 1)),
                    Stretch = Stretch.Uniform
                },
                HorizontalAlignment = HorizontalAlignment.Center
            };
            rect.Loaded += (s, e) =>
            {
                rect.SetBinding(FrameworkElement.WidthProperty,
                    new System.Windows.Data.Binding("ActualWidth") { Source = panel, Converter = new SubtractConverter(6) });
                rect.SetBinding(FrameworkElement.HeightProperty,
                    new System.Windows.Data.Binding("ActualWidth") { Source = rect });
            };
            iconEl = rect;
        }
        else
        {
            var placeholder = new Border
            {
                CornerRadius = Services.ThemeTokens.Radius(6),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            UiTokens.SetBrush(placeholder, Border.BorderBrushProperty, "border");
            UiTokens.SetBrush(placeholder, Border.BackgroundProperty, "bg.input");
            placeholder.Loaded += (s, e) =>
            {
                placeholder.SetBinding(FrameworkElement.WidthProperty,
                    new System.Windows.Data.Binding("ActualWidth") { Source = panel, Converter = new SubtractConverter(6) });
                placeholder.SetBinding(FrameworkElement.HeightProperty,
                    new System.Windows.Data.Binding("ActualWidth") { Source = placeholder });
            };
            iconEl = placeholder;
        }
        iconEl.HorizontalAlignment = HorizontalAlignment.Center;
        iconEl.Margin = new Thickness(0, 0, 0, 4);
        panel.Children.Add(iconEl);
        panel.Children.Add(CreateNameTextBlock(item.Name, center: true));
        return panel;
    }

    /// <summary>按钮内容（图标 + 名称）</summary>
    internal object BuildItemContent(QuickItem item, HorizontalAlignment align = HorizontalAlignment.Center)
    {
        BitmapSource? imgIcon = null;
        string? emojiIcon = null;
        if (!string.IsNullOrEmpty(item.Icon))
        {
            if (FaviconService.IsPathIcon(item.Icon)) imgIcon = FaviconService.LoadFileIcon(item.Icon);
            else emojiIcon = item.Icon;
        }
        if (imgIcon == null && emojiIcon == null && item.Type == "program")
            imgIcon = FaviconService.LoadFileIcon(item.Target);

        var nameTb = CreateNameTextBlock(item.Name, center: false);

        if (emojiIcon != null)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align };
            panel.Children.Add(new Emoji.Wpf.TextBlock { Text = emojiIcon, FontSize = UiTokens.Font("body", 13), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            panel.Children.Add(nameTb);
            return panel;
        }
        if (imgIcon != null)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align };
            panel.Children.Add(new Image { Source = imgIcon, Width = 14, Height = 14, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            panel.Children.Add(nameTb);
            return panel;
        }
        return nameTb;
    }

    /// <summary>快捷项名称文本（emoji 代理对时用 Emoji.Wpf.TextBlock，否则原生 TextBlock 支持截断）</summary>
    private TextBlock CreateNameTextBlock(string? name, bool center)
    {
        bool hasEmoji = (name ?? "").Any(char.IsHighSurrogate);
        TextBlock tb = hasEmoji
            ? new Emoji.Wpf.TextBlock { Text = name ?? "" }
            : new TextBlock { Text = name ?? "", TextTrimming = TextTrimming.CharacterEllipsis };
        tb.FontSize = UiTokens.Font("small", 11);
        tb.VerticalAlignment = VerticalAlignment.Center;
        tb.ToolTip = name;
        if (center)
        {
            tb.HorizontalAlignment = HorizontalAlignment.Stretch;
            tb.TextAlignment = TextAlignment.Center;
        }
        return tb;
    }

    // ---- 图标自愈 ----

    private void HealProgramIconAsync(Button btn, QuickItem item, string iconPath, bool largeIcon)
    {
        System.Threading.Tasks.Task.Run(async () =>
        {
            BitmapSource? src = null;
            for (int attempt = 0; attempt < 6 && src == null; attempt++)
            {
                await System.Threading.Tasks.Task.Delay(300);
                src = FaviconService.LoadFileIcon(iconPath);
            }
            if (src == null) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                btn.Content = largeIcon ? BuildLargeIconContent(item) : BuildItemContent(item, HorizontalAlignment.Left);
            });
        });
    }

    private void HealUrlIconAsync(Button btn, QuickItem item, bool largeIcon)
    {
        var url = item.Target;
        System.Threading.Tasks.Task.Run(async () =>
        {
            string? path = null;
            try { path = await FaviconService.FetchFaviconThrottledAsync(url); }
            catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", "heal fetch threw: " + ex.Message); }
            Framework.RuntimeLog.Debug("Favicon", $"heal {url} -> {(path ?? "<null>")}");
            if (string.IsNullOrEmpty(path)) return;
            var src = FaviconService.LoadFileIcon(path);
            if (src == null) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                item.Icon = path;
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                btn.Content = largeIcon ? BuildLargeIconContent(item) : BuildItemContent(item, HorizontalAlignment.Left);
            });
        });
    }

    // ---- 辅助 ----

    /// <summary>减法转换器：值 - offset，上限 40</summary>
    private sealed class SubtractConverter(double offset) : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => value is double d ? Math.Min(40.0, Math.Max(0, d - offset)) : 0.0;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
}

/// <summary>简单链式扩展，减少 builder 里的临时变量</summary>
internal static class WidgetBuilderExtensions
{
    internal static T Also<T>(this T obj, Action<T> action) { action(obj); return obj; }
}
