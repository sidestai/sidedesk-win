using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Nodes;
using SideDesk.Views;

namespace SideDesk.UI;

/// <summary>
/// AGENT 项目跟踪管理面（#877）：左列平台、右列该平台全部项目，checkbox 勾选要跟踪的项目；
/// 确定后勾选集合落 <see cref="PanelItem.AgentTracked"/>，卡片仅显示勾选者。
///
/// <para><b>默认态</b>：未配置（null）时打开默认全勾选（与卡片「显示全部」的现状一致），
/// 保存即把选择显式冻结；已配置时按存储集合回显。打开期间订阅
/// <see cref="AgentWatchService.Changed"/>  live 刷新（新项目按默认勾选态出现），关闭退订。</para>
///
/// <para>与 <see cref="AgentCardBuilder.ShowHookManager"/> 同款：UI 层自建 <see cref="ThemedWindow"/>，
/// 颜色/字号/样式全走 token，不出现资源键字面量。</para>
/// </summary>
internal static class AgentTaskManager
{
    /// <summary>管理面共享状态（渲染函数与按钮接线共用，避免闭包散抓宿主局部量）。</summary>
    private sealed class State
    {
        public required AgentWatchService Service { get; init; }
        public required IReadOnlyList<AgentPlatformInfo> Platforms { get; init; }
        public required Dictionary<string, bool> Checks { get; init; }
        public bool DefaultChecked { get; init; }
        public string SelectedId { get; set; } = "";
        public required StackPanel LeftList { get; init; }
        public required StackPanel RightList { get; init; }
        public required TextBlock RightTitle { get; init; }
    }

    /// <summary>打开管理面（模态）：左平台 / 右项目勾选；确定落库并重绘卡片。</summary>
    internal static void Show(PanelItem item, PanelCardContext ctx)
    {
        var service = Composition.AppContainer.Resolve<AgentWatchService>();
        var platforms = service.Platforms;
        var st = new State
        {
            Service = service,
            Platforms = platforms,
            Checks = InitChecks(item),
            DefaultChecked = item.AgentTracked == null,
            SelectedId = FirstPlatformId(platforms),
            LeftList = new StackPanel(),
            RightList = new StackPanel(),
            RightTitle = MakeText("", "small", "text.main", bold: true)
        };

        var dialog = new ThemedWindow
        {
            Title = Lang.T("nativePanel.manageTasks"),
            Width = 720,
            Height = 540,
            MinWidth = 560,
            MinHeight = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            CloseOnEscape = true,
            Owner = ctx.MainWindow
        };
        UiTokens.SetBrush(dialog, Window.BackgroundProperty, "bg.dialog");
        UiTokens.SetBrush(dialog, Window.ForegroundProperty, "text.main");

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var intro = MakeText(Lang.T("agentWatch.taskIntro"), "small", "text.muted", wrap: true);
        intro.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(intro, 0);
        root.Children.Add(intro);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var leftScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 12, 0),
            Content = st.LeftList
        };
        Grid.SetColumn(leftScroll, 0);
        body.Children.Add(leftScroll);

        var rightHead = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(st.RightTitle, Dock.Left);
        rightHead.Children.Add(st.RightTitle);
        var headBtns = new StackPanel { Orientation = Orientation.Horizontal };
        // 头按钮字号收至 small（与右列行文字同级）、宽度自适应：固定宽+body 字号会裁切多语言标签
        var selectAllBtn = MakeButton(Lang.T("agentWatch.selectAll"), "button.standard", double.NaN, "small");
        var clearAllBtn = MakeButton(Lang.T("agentWatch.clearAll"), "button.standard", double.NaN, "small");
        clearAllBtn.Margin = new Thickness(6, 0, 0, 0);
        headBtns.Children.Add(selectAllBtn);
        headBtns.Children.Add(clearAllBtn);
        DockPanel.SetDock(headBtns, Dock.Right);
        rightHead.Children.Add(headBtns);

        var rightPane = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(rightHead, Dock.Top);
        rightPane.Children.Add(rightHead);
        rightPane.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = st.RightList });
        Grid.SetColumn(rightPane, 1);
        body.Children.Add(rightPane);

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancelBtn = MakeButton(Lang.T("common.cancel"), "button.standard", 80);
        cancelBtn.Click += (_, _) => dialog.Close();
        var okBtn = MakeButton(Lang.T("common.confirm"), "button.primary", 80);
        okBtn.Margin = new Thickness(8, 0, 0, 0);
        okBtn.Click += (_, _) => { Save(item, ctx, st); dialog.Close(); };
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(okBtn);
        Grid.SetRow(btnPanel, 2);
        root.Children.Add(btnPanel);

        selectAllBtn.Click += (_, _) => SetPlatformChecks(st, true);
        clearAllBtn.Click += (_, _) => SetPlatformChecks(st, false);

        void OnChanged() => UiDispatch.Post(() => { RenderLeft(st); RenderRight(st); });
        service.Changed += OnChanged;
        dialog.Closed += (_, _) => service.Changed -= OnChanged;

        RenderLeft(st);
        RenderRight(st);
        dialog.Content = root;
        dialog.ShowDialog();
    }

    /// <summary>回显勾选集合：已配置按存储键置 true；未配置留空字典（取值时回落默认全勾选）。</summary>
    private static Dictionary<string, bool> InitChecks(PanelItem item)
    {
        var checks = new Dictionary<string, bool>();
        if (item.AgentTracked == null) return checks;
        foreach (var key in item.AgentTracked) checks[key] = true;
        return checks;
    }

    /// <summary>默认选中首个已安装平台；都未安装则选首个（右侧给空态）。</summary>
    private static string FirstPlatformId(IReadOnlyList<AgentPlatformInfo> platforms)
        => platforms.FirstOrDefault(p => p.IsInstalled)?.Id ?? platforms.FirstOrDefault()?.Id ?? "";

    private static void RenderLeft(State st)
    {
        st.LeftList.Children.Clear();
        foreach (var p in st.Platforms)
        {
            int count = st.Service.AllProjects.Count(pr => pr.PlatformId == p.Id);
            st.LeftList.Children.Add(BuildPlatformRow(p, count, p.Id == st.SelectedId, () =>
            {
                st.SelectedId = p.Id;
                RenderLeft(st);
                RenderRight(st);
            }));
        }
    }

    private static void RenderRight(State st)
    {
        var projects = st.Service.AllProjects.Where(pr => pr.PlatformId == st.SelectedId).ToList();
        string name = st.Platforms.FirstOrDefault(p => p.Id == st.SelectedId)?.DisplayName ?? st.SelectedId;
        st.RightTitle.Text = $"{name} · {Lang.TF("agentWatch.projectCount", projects.Count)}";
        st.RightList.Children.Clear();
        if (projects.Count == 0)
        {
            var tip = MakeText(Lang.T("agentWatch.noSessions"), "small", "text.muted", wrap: true);
            tip.Margin = new Thickness(0, 8, 0, 8);
            st.RightList.Children.Add(tip);
            return;
        }
        foreach (var pr in projects)
        {
            string key = AgentWatchService.ProjectKey(pr);
            st.RightList.Children.Add(BuildProjectRow(pr, st.Checks.TryGetValue(key, out var v) ? v : st.DefaultChecked,
                on => st.Checks[key] = on));
        }
    }

    /// <summary>全选/全不选只作用于当前平台；其余平台的勾选保留在字典里。</summary>
    private static void SetPlatformChecks(State st, bool value)
    {
        foreach (var pr in st.Service.AllProjects.Where(pr => pr.PlatformId == st.SelectedId))
            st.Checks[AgentWatchService.ProjectKey(pr)] = value;
        RenderRight(st);
    }

    /// <summary>落库：勾选键集合（含打开期间新出现项目的默认态）写回卡片配置并重绘。</summary>
    private static void Save(PanelItem item, PanelCardContext ctx, State st)
    {
        var keys = new HashSet<string>(st.Checks.Keys);
        foreach (var pr in st.Service.AllProjects) keys.Add(AgentWatchService.ProjectKey(pr));
        item.AgentTracked = keys.Where(k => st.Checks.TryGetValue(k, out var v) ? v : st.DefaultChecked).ToList();
        ctx.ConfigManager?.Save();
        ctx.Refresh?.Invoke();
    }

    /// <summary>左列平台行：显示名 + 项目数/未安装；选中行高亮，点击切换右列。</summary>
    private static UIElement BuildPlatformRow(AgentPlatformInfo p, int count, bool selected, Action onSelect)
    {
        var border = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 4),
            CornerRadius = ThemeTokens.Radius(4),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        UiTokens.SetBrush(border, Border.BackgroundProperty, selected ? "selection.bg" : "bg.dialog");
        var col = new StackPanel();
        col.Children.Add(MakeText(p.DisplayName, "small", "text.main", bold: true));
        var sub = MakeText(p.IsInstalled ? Lang.TF("agentWatch.projectCount", count) : Lang.T("agentWatch.notInstalled"),
            "tiny", "text.muted");
        sub.Margin = new Thickness(0, 1, 0, 0);
        col.Children.Add(sub);
        border.Child = col;
        border.MouseLeftButtonUp += (_, _) => onSelect();
        return border;
    }

    /// <summary>右列项目行：整行是一个 CheckBox（点文字也切换），内容 = 项目名 + 副行（平台·会话数·时间）。</summary>
    private static UIElement BuildProjectRow(AgentProject p, bool isChecked, Action<bool> onToggle)
    {
        var col = new StackPanel();
        col.Children.Add(MakeText(p.ProjectName.Length > 0 ? p.ProjectName : p.ProjectPath, "small", "text.main"));
        var sub = MakeText(AgentBoardNode.FormatSub(p), "tiny", "text.muted");
        sub.Margin = new Thickness(0, 1, 0, 0);
        col.Children.Add(sub);
        var box = new CheckBox
        {
            IsChecked = isChecked,
            Content = col,
            Margin = new Thickness(0, 3, 0, 3),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        UiTokens.SetBrush(box, Control.ForegroundProperty, "text.main");
        box.Checked += (_, _) => onToggle(true);
        box.Unchecked += (_, _) => onToggle(false);
        return box;
    }

    private static TextBlock MakeText(string text, string font, string brush, bool bold = false, bool wrap = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = UiTokens.Font(font),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        if (bold) tb.FontWeight = FontWeights.SemiBold;
        UiTokens.SetBrush(tb, TextBlock.ForegroundProperty, brush);
        return tb;
    }

    private static Button MakeButton(string label, string style, double width, string? font = null)
    {
        var b = new Button { Content = label, Width = width, Style = UiTokens.Style(style) };
        if (font != null) b.FontSize = UiTokens.Font(font);
        return b;
    }
}