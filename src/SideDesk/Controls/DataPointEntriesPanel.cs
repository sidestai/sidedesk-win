using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 数据点位多条目编辑器（可增删改每点的 变量名/网址/选择器类型/选择器/间隔/提取）。
/// 语义与「设置→数据模板」的点位编辑区对齐，供数据项配置对话框复用；
/// 支持只读模式（模板来源看板点位不可改，见产品文档 §5.6 第 4 条）。
/// 皮肤资源一律 SetResourceReference（跟随换肤，符合皮肤耦合门禁）。
/// </summary>
public sealed class DataPointEntriesPanel : StackPanel
{
    /// <summary>单条点位的动态 UI 引用集</summary>
    private sealed class EntryUi
    {
        public Border Root = null!;
        public TextBlock HeaderText = null!;
        public Button RemoveBtn = null!;
        public TextBox VarBox = null!;
        public TextBox UrlBox = null!;
        public ComboBox TypeCombo = null!;
        public TextBox SelectorBox = null!;
        public TextBox IntervalBox = null!;
        public Button AdvToggle = null!;
        public StackPanel AdvPanel = null!;
        public TextBox RegexBox = null!;
        public TextBox FormatBox = null!;
    }

    private readonly StackPanel _entriesPanel = new();
    private readonly List<EntryUi> _entries = new();
    private readonly Button _addBtn;
    private bool _readOnly;

    public DataPointEntriesPanel()
    {
        Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 320,
            Content = _entriesPanel
        });
        _addBtn = new Button
        {
            Content = Framework.Lang.T("data.addDataPoint"),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _addBtn.SetResourceReference(StyleProperty, "StandardButtonStyle");
        _addBtn.SetResourceReference(Control.FontSizeProperty, "FontSizeSmall");
        _addBtn.Click += (s, e) => AddPoint(null);
        Children.Add(_addBtn);
        AddPoint(null); // 默认一条
    }

    /// <summary>
    /// 外部作用域已占用的变量名集合（大小写不敏感），由调用方（数据看板对话框）维护：
    /// 自动命名 var1/var2/… 时跳过这些名字，避免与其他看板/后台数据项/变量集撞名。
    /// </summary>
    public ISet<string>? ReservedVarNames { get; set; }

    /// <summary>是否为系统自动命名的占位变量名（varN 形式）。用户从未手填过，撞名时可静默改名不阻塞保存</summary>
    public static bool IsAutoVarName(string? s) =>
        !string.IsNullOrEmpty(s) && s.Length > 3 && s.StartsWith("var", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(s.AsSpan(3), out _);

    /// <summary>取下一个未被 taken 占用的自动占位名 varN（从 1 起探测）</summary>
    public static string NextFreeVarName(ISet<string> taken)
    {
        int n = 1;
        while (taken.Contains("var" + n)) n++;
        return "var" + n;
    }

    /// <summary>只读模式：模板来源看板点位不可改（输入禁用、隐藏增删按钮）</summary>
    public bool ReadOnly
    {
        get => _readOnly;
        set
        {
            _readOnly = value;
            _addBtn.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            foreach (var en in _entries)
            {
                en.RemoveBtn.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
                // 只读态展开高级区，保证收进高级区的变量名/间隔仍可见
                en.AdvPanel.Visibility = value ? Visibility.Visible : en.AdvPanel.Visibility;
                en.VarBox.IsReadOnly = value;
                en.UrlBox.IsReadOnly = value;
                en.SelectorBox.IsReadOnly = value;
                en.IntervalBox.IsReadOnly = value;
                en.RegexBox.IsReadOnly = value;
                en.FormatBox.IsReadOnly = value;
                en.TypeCombo.IsEnabled = !value;
                en.AdvToggle.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            }
        }
    }

    /// <summary>重排条目序号并维护删除按钮可用态（至少保留一条）</summary>
    private void RefreshEntryState()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            _entries[i].HeaderText.Text = Framework.Lang.TF("data.dataPointIndex", i + 1);
            _entries[i].RemoveBtn.IsEnabled = _entries.Count > 1;
        }
    }

    private TextBox Input(Thickness margin, bool multiline = false)
    {
        var tb = new TextBox
        {
            Margin = margin,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 48 : 0,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
        };
        tb.SetResourceReference(StyleProperty, "GlobalTextBoxStyle");
        return tb;
    }

    private Emoji.Wpf.TextBlock Lbl(string key)
    {
        var tb = new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T(key),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 3)
        };
        tb.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextSec");
        tb.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmall");
        return tb;
    }

    /// <summary>新增一条点位（initial 非空时预填）</summary>
    public void AddPoint(TemplateSelector? initial)
    {
        var ui = new EntryUi
        {
            Root = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(6),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8)
            }
        };
        ui.Root.SetResourceReference(Border.BackgroundProperty, "BrushBG");
        ui.Root.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 4; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ui.Root.Child = g;

        void Cell(UIElement el, int row, int col, int colSpan = 1)
        {
            Grid.SetRow(el, row);
            Grid.SetColumn(el, col);
            if (colSpan > 1) Grid.SetColumnSpan(el, colSpan);
            g.Children.Add(el);
        }
        StackPanel Field(string labelKey, UIElement input)
        {
            var cell = new StackPanel();
            cell.Children.Add(Lbl(labelKey));
            cell.Children.Add(input);
            return cell;
        }

        // 头部：数据点 {i} + 删除
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        ui.HeaderText = new Emoji.Wpf.TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        ui.HeaderText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMain");
        ui.RemoveBtn = new Button
        {
            Content = Framework.Lang.T("common.delete"),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        ui.RemoveBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        ui.RemoveBtn.SetResourceReference(Control.FontSizeProperty, "FontSizeSmall");
        DockPanel.SetDock(ui.RemoveBtn, Dock.Right);
        header.Children.Add(ui.RemoveBtn);
        header.Children.Add(ui.HeaderText);
        Cell(header, 0, 0, 3);

        // 行1：选择器类型 | 目标网址（留空用上级兜底）；变量名与间隔收进高级选项
        ui.TypeCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 8), IsEditable = false };
        ui.TypeCombo.SetResourceReference(StyleProperty, "GlobalComboBoxStyle");
        ui.TypeCombo.Items.Add(new ComboBoxItem { Content = "XPath", Tag = "xpath" });
        ui.TypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.cssSelector"), Tag = "css" });
        ui.TypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.regularExpression"), Tag = "regex" });
        ui.TypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.jsScript"), Tag = "js" });
        ui.TypeCombo.SelectedIndex = 0;
        Cell(Field("settings.selectorType", ui.TypeCombo), 1, 0);
        ui.UrlBox = Input(new Thickness(0, 0, 0, 8));
        Cell(Field("common.targetUrl", ui.UrlBox), 1, 2);

        // 行2：选择器内容（跨双列，多行）
        ui.SelectorBox = Input(new Thickness(0, 0, 0, 8), multiline: true);
        Cell(Field("settings.selectorContent", ui.SelectorBox), 2, 0, 3);

        // 行3：高级选项（折叠）：变量名 | 刷新间隔 + 正则后过滤 + 格式串
        bool advOpen = false;
        ui.AdvToggle = new Button
        {
            Content = Framework.Lang.T("advanced.advancedOptions") + " ▸",
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 0)
        };
        ui.AdvToggle.SetResourceReference(StyleProperty, "GhostButtonStyle");
        ui.AdvToggle.SetResourceReference(Control.FontSizeProperty, "FontSizeSmall");
        ui.AdvPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var advRow1 = new Grid();
        advRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        advRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        advRow1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ui.VarBox = Input(new Thickness(0, 0, 0, 8));
        ui.IntervalBox = Input(new Thickness(0, 0, 0, 8));
        ui.IntervalBox.Text = "60";
        var varCell = new StackPanel();
        varCell.Children.Add(Lbl("settings.variableNameHint"));
        varCell.Children.Add(ui.VarBox);
        Grid.SetColumn(varCell, 0);
        var intervalCell = new StackPanel();
        intervalCell.Children.Add(Lbl("settings.refreshIntervalSeconds"));
        intervalCell.Children.Add(ui.IntervalBox);
        Grid.SetColumn(intervalCell, 2);
        advRow1.Children.Add(varCell);
        advRow1.Children.Add(intervalCell);
        ui.AdvPanel.Children.Add(advRow1);
        ui.AdvPanel.Children.Add(Lbl("settings.extractRegexOptional"));
        ui.RegexBox = Input(new Thickness(0, 0, 0, 8));
        ui.AdvPanel.Children.Add(ui.RegexBox);
        ui.AdvPanel.Children.Add(Lbl("settings.extractFormatOptional"));
        ui.FormatBox = Input(new Thickness(0, 0, 0, 2));
        ui.AdvPanel.Children.Add(ui.FormatBox);
        ui.AdvToggle.Click += (s, ev) =>
        {
            advOpen = !advOpen;
            ui.AdvPanel.Visibility = advOpen ? Visibility.Visible : Visibility.Collapsed;
            ui.AdvToggle.Content = Framework.Lang.T("advanced.advancedOptions") + (advOpen ? " ▾" : " ▸");
        };
        var advWrap = new StackPanel();
        advWrap.Children.Add(ui.AdvToggle);
        advWrap.Children.Add(ui.AdvPanel);
        Cell(advWrap, 3, 0, 3);

        ui.RemoveBtn.Click += (s, ev) =>
        {
            if (_entries.Count <= 1) return;
            _entries.Remove(ui);
            _entriesPanel.Children.Remove(ui.Root);
            RefreshEntryState();
        };

        // 预填
        if (initial != null)
        {
            ui.VarBox.Text = initial.VarKey ?? "";
            ui.UrlBox.Text = initial.TargetUrl ?? "";
            ui.SelectorBox.Text = initial.Selector ?? "";
            ui.IntervalBox.Text = (initial.RefreshIntervalSeconds > 0 ? initial.RefreshIntervalSeconds : 60).ToString();
            ui.RegexBox.Text = initial.ExtractRegex ?? "";
            ui.FormatBox.Text = initial.ExtractFormat ?? "";
            var st = (initial.SelectorType ?? "xpath").ToLowerInvariant();
            for (int i = 0; i < ui.TypeCombo.Items.Count; i++)
            {
                if (ui.TypeCombo.Items[i] is ComboBoxItem ci && (ci.Tag as string) == st)
                { ui.TypeCombo.SelectedIndex = i; break; }
            }
        }

        _entries.Add(ui);
        _entriesPanel.Children.Add(ui.Root);
        RefreshEntryState();
        if (_readOnly) ApplyReadOnlyTo(ui);
    }

    /// <summary>对单条应用只读态（ReadOnly 属性设置后新增的条目也需套用）</summary>
    private void ApplyReadOnlyTo(EntryUi en)
    {
        en.RemoveBtn.Visibility = Visibility.Collapsed;
        en.AdvPanel.Visibility = Visibility.Visible;
        en.VarBox.IsReadOnly = true;
        en.UrlBox.IsReadOnly = true;
        en.SelectorBox.IsReadOnly = true;
        en.IntervalBox.IsReadOnly = true;
        en.RegexBox.IsReadOnly = true;
        en.FormatBox.IsReadOnly = true;
        en.TypeCombo.IsEnabled = false;
        en.AdvToggle.Visibility = Visibility.Collapsed;
    }

    /// <summary>清空并按给定点位重建条目</summary>
    public void SetPoints(IReadOnlyList<TemplateSelector>? points)
    {
        _entries.Clear();
        _entriesPanel.Children.Clear();
        if (points == null || points.Count == 0)
        {
            AddPoint(null);
        }
        else
        {
            foreach (var p in points) AddPoint(p);
        }
        RefreshEntryState();
    }

    /// <summary>收集当前编辑的点位（间隔解析失败回退 60，最低 10 秒，与模板编辑器一致）；变量名留空按序自动命名 var1/var2/…</summary>
    public List<TemplateSelector> GetPoints()
    {
        // 先收集手填变量名 + 外部作用域已占用名，自动命名时一并跳过避免组内/跨看板撞名
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ReservedVarNames != null)
            foreach (var r in ReservedVarNames) used.Add(r);
        foreach (var en in _entries)
        {
            var typed = en.VarBox.Text.Trim();
            if (typed.Length > 0) used.Add(typed);
        }
        int next = 1;
        var list = new List<TemplateSelector>(_entries.Count);
        foreach (var en in _entries)
        {
            var vk = en.VarBox.Text.Trim();
            if (vk.Length == 0)
            {
                while (used.Contains("var" + next)) next++;
                vk = "var" + next;
                used.Add(vk);
            }
            int interval = 60;
            int.TryParse(en.IntervalBox.Text, out interval);
            if (interval < 10) interval = 10;
            list.Add(new TemplateSelector
            {
                VarKey = vk,
                TargetUrl = en.UrlBox.Text.Trim(),
                Selector = en.SelectorBox.Text.Trim(),
                SelectorType = (en.TypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "xpath",
                RefreshIntervalSeconds = interval,
                ExtractRegex = string.IsNullOrWhiteSpace(en.RegexBox.Text) ? null : en.RegexBox.Text.Trim(),
                ExtractFormat = string.IsNullOrWhiteSpace(en.FormatBox.Text) ? null : en.FormatBox.Text.Trim()
            });
        }
        return list;
    }

    /// <summary>
    /// 与外部作用域撞名的自动占位变量名（varN）静默改为下一个空闲名：
    /// varN 是系统代填的占位名（用户从未手填），不应阻塞编辑；
    /// 用户手填的自定义名不在此处理（撞名仍由对话框校验报错）。
    /// </summary>
    public void RenameCollidingAutoVarKeys(ISet<string> reserved)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in reserved) taken.Add(r);
        foreach (var en in _entries)
        {
            var t = en.VarBox.Text.Trim();
            if (t.Length > 0) taken.Add(t);
        }
        foreach (var en in _entries)
        {
            var t = en.VarBox.Text.Trim();
            if (!IsAutoVarName(t) || !reserved.Contains(t)) continue;
            var fresh = NextFreeVarName(taken);
            en.VarBox.Text = fresh;
            taken.Add(fresh);
        }
    }

    /// <summary>按序号回写第 index 条的变量名（后端唯一性校验撞名自动改名后同步 UI 与保存结果）</summary>
    public void SetVarKeyAt(int index, string varKey)
    {
        if (index >= 0 && index < _entries.Count) _entries[index].VarBox.Text = varKey;
    }
}
