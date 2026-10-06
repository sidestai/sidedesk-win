using SideDesk.Framework;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;

namespace SideDesk.Views;

/// <summary>
/// 分组/计时器对话框（#331：从 QuickGroupUIService 主文件迁出）。
/// 新增分组 / 编辑分组 / 新建分组名 / 编辑计时器 / 「+」与快捷添加菜单。
/// 外观一律经 <see cref="UiTokens"/> 语义名，保持新文件主题耦合额度为 0。
/// </summary>
internal sealed partial class QuickGroupDialogs
{
    // ---- 新增分组 ----

    /// <summary>显示添加分组对话框</summary>
    public void ShowAddGroupDialog()
    {
        var dialog = new Window
        {
            Title = Framework.Lang.T("nativePanel.addGroup"),
            Width = 350, Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Owner = OwnerWindow
        };
        UiTokens.SetBrush(dialog, Window.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(dialog, Window.ForegroundProperty, "text.main");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 15, 10, 5) };
        var nameLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.nameLabel"), VerticalAlignment = VerticalAlignment.Center, Width = 50 };
        UiTokens.SetBrush(nameLabel, TextBlock.ForegroundProperty, "text.main");
        namePanel.Children.Add(nameLabel);
        var nameBox = new TextBox { Width = 220, Text = Framework.Lang.T("nativePanel.newGroup") };
        namePanel.Children.Add(nameBox);
        Grid.SetRow(namePanel, 0);
        grid.Children.Add(namePanel);

        var colPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 5, 10, 5) };
        var colLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.columnCountLabel"), VerticalAlignment = VerticalAlignment.Center, Width = 50 };
        UiTokens.SetBrush(colLabel, TextBlock.ForegroundProperty, "text.main");
        colPanel.Children.Add(colLabel);
        var colCombo = new ComboBox { Width = 100, Style = UiTokens.Style("comboBox.global") };
        colCombo.Items.Add(Framework.Lang.T("nativePanel.1Column"));
        colCombo.Items.Add(Framework.Lang.T("nativePanel.2Columns"));
        colCombo.Items.Add(Framework.Lang.T("nativePanel.3Columns"));
        colCombo.Items.Add(Framework.Lang.T("nativePanel.4Columns"));
        colCombo.SelectedIndex = 0;
        colPanel.Children.Add(colCombo);
        Grid.SetRow(colPanel, 1);
        grid.Children.Add(colPanel);

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 15, 10, 10) };
        var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = UiTokens.Style("button.primary") };
        var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = UiTokens.Style("button.standard") };
        okBtn.Click += (s, ev) =>
        {
            string name = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(name)) { ThemedMessageBox.Show(OwnerWindow, Framework.Lang.T("settings.pleaseEnterAName")); return; }
            var group = new QuickGroup { Name = name, Columns = colCombo.SelectedIndex + 1 };
            Composition.AppContainer.Resolve<QuickGroupService>().AddGroup(group, OwnerWindowConfig);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            AddGroupToUI(group);
            dialog.Close();
        };
        cancelBtn.Click += (s, ev) => dialog.Close();
        btnPanel.Children.Add(okBtn); btnPanel.Children.Add(cancelBtn);
        Grid.SetRow(btnPanel, 2);
        grid.Children.Add(btnPanel);

        dialog.Content = grid;
        dialog.ShowDialog();
    }

    // ---- 编辑分组 ----

    /// <summary>编辑快捷组对话框：分组名 / 列数 / 显示模式 / 所属团队</summary>
    public void ShowEditGroupDialog(QuickGroup group)
    {
        var dialog = new Window
        {
            Title = Framework.Lang.T("nativePanel.editShortcutGroup"),
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = OwnerWindow
        };
        UiTokens.SetBrush(dialog, Window.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(dialog, Window.ForegroundProperty, "text.main");
        dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

        var radioStyle = UiTokens.Style("radio.dark");
        var root = new StackPanel { Margin = new Thickness(20) };

        void AddLabel(string langKey, double topMargin = 0)
        {
            var lbl = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T(langKey),
                FontSize = UiTokens.Font("small", 11),
                Margin = new Thickness(0, topMargin, 0, 6)
            };
            UiTokens.SetBrush(lbl, TextBlock.ForegroundProperty, "text.secondary");
            root.Children.Add(lbl);
        }

        AddLabel("common.groupName");
        var nameBox = new TextBox { Text = group.Name, Style = UiTokens.Style("textBox.global") };
        root.Children.Add(nameBox);

        AddLabel("common.columnCount", 14);
        int selectedCol = Math.Clamp(group.Columns, 1, 4);
        var colPanel = new StackPanel { Orientation = Orientation.Horizontal };
        for (int c = 1; c <= 4; c++)
        {
            int col = c;
            var r = new RadioButton
            {
                Content = Framework.Lang.TF("nativePanel.columnCountValue", col),
                Style = radioStyle,
                IsChecked = col == selectedCol,
                Margin = new Thickness(0, 0, 16, 0)
            };
            r.Checked += (s, ev) => selectedCol = col;
            colPanel.Children.Add(r);
        }
        root.Children.Add(colPanel);

        AddLabel("common.displayMode", 14);
        string selectedMode = group.DisplayMode ?? "grid";
        var modePanel = new StackPanel { Orientation = Orientation.Horizontal };
        var modes = new[] { ("grid", Framework.Lang.T("nativePanel.largeIcons")), ("list", Framework.Lang.T("common.list")), ("popup", Framework.Lang.T("common.popupMenu")) };
        foreach (var (modeKey, modeLabel) in modes)
        {
            var r = new RadioButton
            {
                Content = modeLabel,
                Style = radioStyle,
                IsChecked = modeKey == selectedMode,
                Margin = new Thickness(0, 0, 16, 0)
            };
            r.Checked += (s, ev) => selectedMode = modeKey;
            modePanel.Children.Add(r);
        }
        root.Children.Add(modePanel);

        AddLabel("common.affiliatedTeam", 14);
        var teamCombo = new ComboBox { Style = UiTokens.Style("comboBox.global"), IsEditable = false };
        teamCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.personal"), Tag = (string?)null });
        teamCombo.SelectedIndex = 0;
        root.Children.Add(teamCombo);

        string? pendingTeamId = group.TeamId;
        _ = Task.Run(async () =>
        {
            try
            {
                var teams = await Composition.AppContainer.Resolve<TeamService>().ListTeamsAsync();
                await UiDispatch.RunAsync(() =>
                {
                    if (teamCombo.Items.Count > 1) return;
                    if (teams != null)
                    {
                        foreach (var t in teams)
                            teamCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                    }
                    if (!string.IsNullOrEmpty(pendingTeamId))
                    {
                        for (int i = 1; i < teamCombo.Items.Count; i++)
                        {
                            if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == pendingTeamId)
                            { teamCombo.SelectedIndex = i; break; }
                        }
                    }
                });
            }
            catch { }
        });

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancelBtn = new Button
        {
            Content = Framework.Lang.T("common.cancel"),
            Style = UiTokens.Style("button.standard"),
            Margin = new Thickness(0, 0, 10, 0)
        };
        cancelBtn.Click += (s, ev) => dialog.Close();
        var okBtn = new Button
        {
            Content = Framework.Lang.T("common.save"),
            Style = UiTokens.Style("button.primary")
        };
        okBtn.Click += (s, ev) =>
        {
            string name = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(name)) { ThemedMessageBox.Show(OwnerWindow, Framework.Lang.T("nativePanel.enterGroupName")); return; }
            group.Name = name;
            group.Columns = selectedCol;
            group.DisplayMode = selectedMode;
            var selTeam = teamCombo.SelectedItem as ComboBoxItem;
            group.TeamId = selTeam?.Tag as string;
            group.TeamName = string.IsNullOrEmpty(group.TeamId) ? null : selTeam?.Content?.ToString();
            group.OwnerType = string.IsNullOrEmpty(group.TeamId) ? "personal" : "team";
            Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(group);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            dialog.Close();
            RefreshGroupView();
        };
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(okBtn);
        root.Children.Add(btnPanel);

        dialog.Content = root;
        dialog.ShowDialog();
    }

    // ---- 新建分组名（返回 groupId） ----

    /// <summary>弹出分组名称输入对话框，创建分组并返回 groupId；取消返回 null</summary>
    public string ShowCreateGroupDialog()
    {
        string? resultId = null;

        var dialog = new Window
        {
            Title = Framework.Lang.T("nativePanel.newShortcut"),
            Width = 340, Height = 170,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Owner = OwnerWindow
        };
        UiTokens.SetBrush(dialog, Window.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(dialog, Window.ForegroundProperty, "text.main");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 15, 10, 5) };
        var nameLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.groupNameLabel"), VerticalAlignment = VerticalAlignment.Center, Width = 60 };
        UiTokens.SetBrush(nameLabel, TextBlock.ForegroundProperty, "text.main");
        namePanel.Children.Add(nameLabel);
        var nameBox = new TextBox { Width = 220 };
        namePanel.Children.Add(nameBox);
        Grid.SetRow(namePanel, 0);
        grid.Children.Add(namePanel);

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 15, 10, 10) };
        var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = UiTokens.Style("button.primary") };
        var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = UiTokens.Style("button.standard") };
        okBtn.Click += (s, ev) =>
        {
            string name = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(name)) { ThemedMessageBox.Show(OwnerWindow, Framework.Lang.T("nativePanel.enterGroupNameFull")); return; }
            var group = new QuickGroup { Name = name, Columns = 2 };
            Composition.AppContainer.Resolve<QuickGroupService>().AddGroup(group, OwnerWindowConfig);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            resultId = group.Id;
            dialog.Close();
        };
        cancelBtn.Click += (s, ev) => dialog.Close();
        btnPanel.Children.Add(okBtn); btnPanel.Children.Add(cancelBtn);
        Grid.SetRow(btnPanel, 1);
        grid.Children.Add(btnPanel);

        dialog.Content = grid;
        dialog.ShowDialog();
        return resultId!;
    }

    // ---- 编辑计时器 ----

    /// <summary>编辑计时器对话框</summary>
    public void ShowEditTimerDialog(TimerItem timer, PanelItem panel)
    {
        var dialog = new Window
        {
            Title = Framework.Lang.T("nativePanel.editTimer"),
            Width = 380, Height = 240,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false
        };
        UiTokens.SetBrush(dialog, Window.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(dialog, Window.ForegroundProperty, "text.main");

        var rootPanel = new StackPanel { Margin = new Thickness(16) };

        var titleText = new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("nativePanel.editTimer"),
            FontSize = UiTokens.Font("subtitle", 14),
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 16)
        };
        UiTokens.SetBrush(titleText, TextBlock.ForegroundProperty, "text.main");
        rootPanel.Children.Add(titleText);

        void AddFieldLabel(string langKey, double bottomMargin)
        {
            var lbl = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T(langKey),
                FontSize = UiTokens.Font("smallPlus", 12),
                Margin = new Thickness(0, 0, 0, bottomMargin)
            };
            UiTokens.SetBrush(lbl, TextBlock.ForegroundProperty, "text.secondary");
            rootPanel.Children.Add(lbl);
        }

        AddFieldLabel("common.name", 6);
        var nameBox = new TextBox { Text = timer.Name, Style = UiTokens.Style("textBox.global"), Margin = new Thickness(0, 0, 0, 16) };
        rootPanel.Children.Add(nameBox);

        AddFieldLabel("nativePanel.timeoutSeconds", 6);
        var timeoutBox = new TextBox { Text = timer.TimeoutSeconds > 0 ? timer.TimeoutSeconds.ToString() : "", Style = UiTokens.Style("textBox.global"), Margin = new Thickness(0, 0, 0, 20) };
        rootPanel.Children.Add(timeoutBox);

        var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = Framework.Lang.T("common.cancel"),
            Style = UiTokens.Style("button.standard"),
            Width = 75, Margin = new Thickness(0, 0, 10, 0)
        };
        cancelBtn.Click += (s, e) => dialog.Close();
        var saveBtn = new Button
        {
            Content = Framework.Lang.T("common.save"),
            Style = UiTokens.Style("button.primary"),
            Width = 75
        };
        saveBtn.Click += (s, e) =>
        {
            timer.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? Framework.Lang.T("common.timer") : nameBox.Text.Trim();
            if (int.TryParse(timeoutBox.Text, out int timeout) && timeout > 0)
                timer.TimeoutSeconds = timeout;
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            LoadGroups();
            dialog.Close();
        };
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(saveBtn);
        rootPanel.Children.Add(btnPanel);

        dialog.Content = rootPanel;
        dialog.ShowDialog();
    }

    // ---- 「+」菜单 / 快捷添加菜单 ----

    /// <summary>弹出「+」菜单（添加分组/程序/网址/窗口）</summary>
    public void ShowAddMenu(Button target)
    {
        var menu = new ContextMenu();

        var addGroupItem = new MenuItem { Header = Framework.Lang.T("nativePanel.addGroup") };
        addGroupItem.Click += (s, ev) => ShowAddGroupDialog();
        menu.Items.Add(addGroupItem);
        menu.Items.Add(new Separator());

        var addProgItem = new MenuItem { Header = Framework.Lang.T("settings.addProgram") };
        addProgItem.Click += (s, ev) => AddItemToDefaultGroup("program");
        menu.Items.Add(addProgItem);

        var addUrlItem = new MenuItem { Header = Framework.Lang.T("settings.addUrl") };
        addUrlItem.Click += (s, ev) => AddItemToDefaultGroup("url");
        menu.Items.Add(addUrlItem);

        var addWinItem = new MenuItem { Header = Framework.Lang.T("window.addWindow") };
        addWinItem.Click += (s, ev) => ShowPickWindowDialog(null);
        menu.Items.Add(addWinItem);

        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>弹出快捷添加菜单（网页/程序/窗口）</summary>
    public void ShowAddShortcutMenu(UIElement target)
    {
        var menu = new ContextMenu();

        var addUrlItem = new MenuItem { Header = Framework.Lang.T("common.web") };
        addUrlItem.Click += (s, ev) => AddItemToDefaultGroup("url");
        menu.Items.Add(addUrlItem);

        var addProgItem = new MenuItem { Header = Framework.Lang.T("common.program") };
        addProgItem.Click += (s, ev) => AddItemToDefaultGroup("program");
        menu.Items.Add(addProgItem);

        var addWinItem = new MenuItem { Header = Framework.Lang.T("common.window") };
        addWinItem.Click += (s, ev) => ShowPickWindowDialog(null);
        menu.Items.Add(addWinItem);

        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>弹出快捷添加菜单（网页/程序/窗口），添加到指定分组</summary>
    public void ShowAddShortcutMenuForGroup(UIElement target, string groupId)
    {
        var menu = new ContextMenu();

        var addUrlItem = new MenuItem { Header = Framework.Lang.T("common.web") };
        addUrlItem.Click += (s, ev) => ShowAddItemDialog(groupId, null, "url");
        menu.Items.Add(addUrlItem);

        var addProgItem = new MenuItem { Header = Framework.Lang.T("common.program") };
        addProgItem.Click += (s, ev) => ShowAddItemDialog(groupId, null, "program");
        menu.Items.Add(addProgItem);

        var addWinItem = new MenuItem { Header = Framework.Lang.T("common.window") };
        addWinItem.Click += (s, ev) => ShowPickWindowDialog(groupId);
        menu.Items.Add(addWinItem);

        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }
}
