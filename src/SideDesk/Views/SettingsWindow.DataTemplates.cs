using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk;

/// <summary>
/// 设置-数据看板：新建数据模版对话框（支持多数据点位，语义与 Chrome 插件多选择器条目对齐）。
/// 从 SettingsWindow.xaml.cs 拆出的 partial（巨类拆分红线）。
/// </summary>
public partial class SettingsWindow
{
    /// <summary>数据点位条目卡片的动态 UI 引用集</summary>
    private sealed class TemplateEntryUi
    {
        public Border Root = null!;                 // 条目卡片容器
        public TextBlock HeaderText = null!;        // 「数据点 {i}」标题
        public Button RemoveBtn = null!;            // 删除本条目（仅剩一条时禁用）
        public TextBox VarBox = null!;              // 变量名（可选）
        public TextBox UrlBox = null!;              // 目标网址（空=复用模板级）
        public ComboBox TypeCombo = null!;          // 选择器类型 xpath/css/regex/js
        public TextBox SelectorBox = null!;         // 选择器内容（多行）
        public TextBox IntervalBox = null!;         // 刷新间隔（秒）
        public Button AdvToggle = null!;            // 高级选项折叠开关
        public StackPanel AdvPanel = null!;         // 高级选项区（默认折叠）
        public TextBox RegexBox = null!;            // 正则后过滤（可选）
        public TextBox FormatBox = null!;           // 格式串（可选）
    }

    /// <summary>空白转 null（可选字段不落空串）</summary>
    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>预设色板（与原生面板数据项配置对话框一致）</summary>
    private static readonly string[] PresetSwatchColors =
    {
        "#FFFFFF", "#CCCCCC", "#999999", "#666666", "#333333", "#000000",
        "#E74C3C", "#E67E22", "#F39C12", "#F1C40F", "#2ECC71", "#1ABC9C",
        "#3498DB", "#2980B9", "#9B59B6", "#8E44AD", "#34495E", "#1A1A2E"
    };

    /// <summary>色块控件：显示 hex 输入框当前颜色，点击弹出预设色板回写（与数据项配置对话框语义一致）</summary>
    private Border BuildSwatch(TextBox hexBox)
    {
        var wrapper = new Border { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var swatch = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = Services.ThemeTokens.Radius(4),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        swatch.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");
        wrapper.Child = swatch;

        void UpdateSwatch()
        {
            var txt = hexBox.Text.Trim();
            if (txt.Length == 0) { swatch.SetResourceReference(Border.BackgroundProperty, "BrushInputBG"); return; }
            try { swatch.Background = (SolidColorBrush)new BrushConverter().ConvertFrom(txt)!; }
            catch { swatch.SetResourceReference(Border.BackgroundProperty, "BrushInputBG"); }
        }
        UpdateSwatch();
        hexBox.TextChanged += (s, ev) => UpdateSwatch();

        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = wrapper,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            AllowsTransparency = true,
            StaysOpen = false
        };
        var pickerPanel = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(8) };
        pickerPanel.SetResourceReference(Border.BackgroundProperty, "BrushDialogBG");
        pickerPanel.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");
        var colorGrid = new WrapPanel { Width = 180 };
        foreach (var c in PresetSwatchColors)
        {
            var cell = new Border
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(2),
                CornerRadius = Services.ThemeTokens.Radius(3),
                Background = (SolidColorBrush)new BrushConverter().ConvertFrom(c)!,
                BorderThickness = new Thickness(2),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            cell.MouseLeftButtonUp += (s, ev) => { hexBox.Text = c; popup.IsOpen = false; };
            colorGrid.Children.Add(cell);
        }
        pickerPanel.Child = colorGrid;
        popup.Child = pickerPanel;
        swatch.MouseLeftButtonUp += (s, ev) => { popup.IsOpen = !popup.IsOpen; };
        return wrapper;
    }

    private async void AddTemplate_Click(object sender, RoutedEventArgs e)
    {
        // 预加载团队列表
        List<Services.Team>? teams = null;
        try { teams = await Services.TeamService.Instance.ListTeamsAsync(); } catch { }

        var dialog = new Window
        {
            Title = Framework.Lang.T("settings.newDataTemplate"),
            Width = 880,
            SizeToContent = SizeToContent.Height,
            MaxHeight = SystemParameters.PrimaryScreenHeight * 0.85,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Owner = this
        };
        dialog.SetResourceReference(BackgroundProperty, "BrushDialogBG");
        dialog.SetResourceReference(ForegroundProperty, "BrushTextMain");
        dialog.SourceInitialized += (s, ev) => App.UpdateWindowDwmTheme(dialog);

        // 皮肤资源一律走 SetResourceReference（跟随换肤，符合皮肤耦合门禁）
        Emoji.Wpf.TextBlock Lbl(string key)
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
        TextBox Input(Thickness margin, bool multiline = false)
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
        // 小号灰色提示文字
        Emoji.Wpf.TextBlock Hint(string key)
        {
            var tb = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T(key), TextWrapping = TextWrapping.Wrap };
            tb.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmall");
            tb.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMuted");
            return tb;
        }

        var panel = new StackPanel { Margin = new Thickness(20) };

        var titleTb = new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("settings.newDataTemplate"),
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 16)
        };
        titleTb.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSubtitle");
        titleTb.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMain");
        panel.Children.Add(titleTb);

        // 左右布局：左侧基础设置、右侧数据点位（避免对话框纵向过长）
        var bodyGrid = new Grid();
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var basicPanel = new StackPanel();
        var rightPanel = new StackPanel();
        Grid.SetColumn(basicPanel, 0);
        Grid.SetColumn(rightPanel, 2);
        bodyGrid.Children.Add(basicPanel);
        bodyGrid.Children.Add(rightPanel);
        panel.Children.Add(bodyGrid);
        
        // 栏目标题
        Emoji.Wpf.TextBlock SectionHeader(string key)
        {
            var tb = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T(key),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            tb.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMain");
            return tb;
        }
        
        // ===== 左栏：基础设置 =====
        basicPanel.Children.Add(SectionHeader("advanced.basicInfo"));
        
        // 名称
        basicPanel.Children.Add(Lbl("settings.templateName"));
        var nameBox = Input(new Thickness(0, 0, 0, 12));
        basicPanel.Children.Add(nameBox);
        
        // 描述
        basicPanel.Children.Add(Lbl("common.description"));
        var descBox = Input(new Thickness(0, 0, 0, 12));
        basicPanel.Children.Add(descBox);
        
        // 分类
        basicPanel.Children.Add(Lbl("common.category"));
        var categoryBox = Input(new Thickness(0, 0, 0, 12));
        basicPanel.Children.Add(categoryBox);
        
        // 所属团队
        basicPanel.Children.Add(Lbl("common.affiliatedTeam"));
        var teamCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 12) };
        teamCombo.SetResourceReference(StyleProperty, "GlobalComboBoxStyle");
        teamCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.personal"), Tag = null });
        if (teams != null)
        {
            foreach (var t in teams)
                teamCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
        }
        teamCombo.SelectedIndex = 0;
        basicPanel.Children.Add(teamCombo);
        
        // ===== 左栏折叠区：看板显示内容格式（模板级样式，默认折叠） =====
        bool styleOpen = false;
        var styleToggle = new Button
        {
            Content = Framework.Lang.T("data.displayFormatSection") + " ▸",
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0)
        };
        styleToggle.SetResourceReference(StyleProperty, "GhostButtonStyle");
        styleToggle.SetResourceReference(FontSizeProperty, "FontSizeSmall");
        var stylePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        styleToggle.Click += (s, ev) =>
        {
            styleOpen = !styleOpen;
            stylePanel.Visibility = styleOpen ? Visibility.Visible : Visibility.Collapsed;
            styleToggle.Content = Framework.Lang.T("data.displayFormatSection") + (styleOpen ? " ▾" : " ▸");
        };
        basicPanel.Children.Add(styleToggle);
        basicPanel.Children.Add(stylePanel);

        // 颜色 + 粗体 + 字号 同一行（与数据项配置对话框语义一致，颜色直接填 #RRGGBB）
        (DockPanel Row, TextBox Hex, CheckBox Bold, TextBox Size) StyleRow(string labelKey, string boldTipKey)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var lb = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T(labelKey), Width = 34, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(lb, Dock.Left);
            row.Children.Add(lb);
            var size = new TextBox { Width = 46, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            size.SetResourceReference(StyleProperty, "GlobalTextBoxStyle");
            DockPanel.SetDock(size, Dock.Right);
            row.Children.Add(size);
            var bold = new CheckBox
            {
                Content = Framework.Lang.T("common.bold"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = Framework.Lang.T(boldTipKey)
            };
            bold.SetResourceReference(StyleProperty, "DarkCheckBoxStyle");
            DockPanel.SetDock(bold, Dock.Right);
            row.Children.Add(bold);
            var hex = Input(new Thickness(0));
            hex.VerticalAlignment = VerticalAlignment.Center;
            var swatch = BuildSwatch(hex);   // 色块：点击弹预设色板，与 hex 输入框双向同步
            DockPanel.SetDock(swatch, Dock.Left);
            row.Children.Add(swatch);
            row.Children.Add(hex);
            return (row, hex, bold, size);
        }

        // 格式
        stylePanel.Children.Add(Lbl("cloudDrive.formatLabel"));
        var fmtBox = Input(new Thickness(0, 0, 0, 4));
        stylePanel.Children.Add(fmtBox);
        var fmtHint = Hint("nativePanel.valueFormatHint");
        fmtHint.Margin = new Thickness(0, 0, 0, 8);
        stylePanel.Children.Add(fmtHint);

        // 标题 / 数据（颜色 + 粗体 + 字号）
        var (labelStyleRow, labelHexBox, labelBoldCheck, labelSizeBox) = StyleRow("common.titleLabel", "nativePanel.titleTextBold");
        stylePanel.Children.Add(labelStyleRow);
        var (valueStyleRow, valueHexBox, valueBoldCheck, valueSizeBox) = StyleRow("common.data", "nativePanel.valueTextBold");
        stylePanel.Children.Add(valueStyleRow);

        // 水平对齐
        var alignRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var alignLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.horizontalAlignmentLabel"), Width = 62, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(alignLabel, Dock.Left);
        alignRow.Children.Add(alignLabel);
        var alignCombo = new ComboBox { VerticalAlignment = VerticalAlignment.Center };
        alignCombo.SetResourceReference(StyleProperty, "GlobalComboBoxStyle");
        alignCombo.Items.Add(Framework.Lang.T("nativePanel.alignLeft"));
        alignCombo.Items.Add(Framework.Lang.T("nativePanel.center"));
        alignCombo.Items.Add(Framework.Lang.T("nativePanel.alignRight"));
        alignCombo.SelectedIndex = 0;
        alignRow.Children.Add(alignCombo);
        stylePanel.Children.Add(alignRow);
        stylePanel.Children.Add(Hint("nativePanel.colorSwatchHint"));
        
        // ===== 右栏：数据点位（多条目，可增删；语义与 Chrome 插件条目对齐） =====
        rightPanel.Children.Add(SectionHeader("data.dataPoints"));
        var entriesPanel = new StackPanel();
        rightPanel.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 560,
            Content = entriesPanel
        });
        var entries = new List<TemplateEntryUi>();

        // 重排条目序号并维护删除按钮可用态（至少保留一条）
        void RefreshEntryState()
        {
            for (int i = 0; i < entries.Count; i++)
            {
                entries[i].HeaderText.Text = Framework.Lang.TF("data.dataPointIndex", i + 1);
                entries[i].RemoveBtn.IsEnabled = entries.Count > 1;
            }
        }

        // 构建一条数据点位条目卡片（内部双列网格，利用横向空间压缩条目高度）
        TemplateEntryUi BuildEntry()
        {
            var ui = new TemplateEntryUi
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
            for (int r = 0; r < 5; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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

            // 头部（跨双列）：数据点 {i} + 删除按钮
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            ui.HeaderText = new Emoji.Wpf.TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            ui.HeaderText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextMain");
            ui.RemoveBtn = new Button
            {
                Content = Framework.Lang.T("common.delete"),
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            ui.RemoveBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
            ui.RemoveBtn.SetResourceReference(FontSizeProperty, "FontSizeSmall");
            DockPanel.SetDock(ui.RemoveBtn, Dock.Right);
            header.Children.Add(ui.RemoveBtn);
            header.Children.Add(ui.HeaderText);
            Cell(header, 0, 0, 3);

            // 行1：变量名（可选） | 选择器类型
            ui.VarBox = Input(new Thickness(0, 0, 0, 8));
            Cell(Field("settings.variableNameHint", ui.VarBox), 1, 0);
            ui.TypeCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 8), IsEditable = false };
            ui.TypeCombo.SetResourceReference(StyleProperty, "GlobalComboBoxStyle");
            ui.TypeCombo.Items.Add(new ComboBoxItem { Content = "XPath", Tag = "xpath" });
            ui.TypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.cssSelector"), Tag = "css" });
            ui.TypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.regularExpression"), Tag = "regex" });
            ui.TypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.jsScript"), Tag = "js" });
            ui.TypeCombo.SelectedIndex = 0;
            Cell(Field("settings.selectorType", ui.TypeCombo), 1, 2);

            // 行2：目标网址 | 刷新间隔
            ui.UrlBox = Input(new Thickness(0, 0, 0, 8));
            Cell(Field("common.targetUrl", ui.UrlBox), 2, 0);
            ui.IntervalBox = Input(new Thickness(0, 0, 0, 8));
            ui.IntervalBox.Text = "60";
            Cell(Field("settings.refreshIntervalSeconds", ui.IntervalBox), 2, 2);

            // 行3：选择器内容（跨双列，多行）
            ui.SelectorBox = Input(new Thickness(0, 0, 0, 8), multiline: true);
            Cell(Field("settings.selectorContent", ui.SelectorBox), 3, 0, 3);

            // 行4：高级选项（跨双列，默认折叠）：正则后过滤 + 格式串
            bool advOpen = false;
            ui.AdvToggle = new Button
            {
                Content = Framework.Lang.T("advanced.advancedOptions") + " ▸",
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 2, 0, 0)
            };
            ui.AdvToggle.SetResourceReference(StyleProperty, "GhostButtonStyle");
            ui.AdvToggle.SetResourceReference(FontSizeProperty, "FontSizeSmall");
            ui.AdvPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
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
            Cell(advWrap, 4, 0, 3);

            ui.RemoveBtn.Click += (s, ev) =>
            {
                if (entries.Count <= 1) return;
                entries.Remove(ui);
                entriesPanel.Children.Remove(ui.Root);
                RefreshEntryState();
            };
            return ui;
        }

        void AddEntry()
        {
            var ui = BuildEntry();
            entries.Add(ui);
            entriesPanel.Children.Add(ui.Root);
            RefreshEntryState();
        }
        AddEntry(); // 默认一条数据点位

        // 添加数据点按钮
        var addPointBtn = new Button
        {
            Content = Framework.Lang.T("data.addDataPoint"),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 16)
        };
        addPointBtn.SetResourceReference(StyleProperty, "StandardButtonStyle");
        addPointBtn.Click += (s, ev) => AddEntry();
        rightPanel.Children.Add(addPointBtn);

        // 底部按钮：左=帮助（打开在线帮助），右=取消/保存
        var btnPanel = new DockPanel { LastChildFill = false };
        var helpBtn = new Button { Content = Framework.Lang.T("common.help"), Padding = new Thickness(12, 8, 12, 8) };
        helpBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        helpBtn.Click += (s, ev) =>
        {
            // 帮助文档按语言分流：中文站 / 国际站
            string helpUrl = Framework.Lang.Current.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? "https://sidedesk.bigjing.com/help/card-databoard"
                : "https://sidedesktop.com/help/card-databoard";
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(helpUrl) { UseShellExecute = true }); } catch { }
        };
        DockPanel.SetDock(helpBtn, Dock.Left);
        btnPanel.Children.Add(helpBtn);
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(rightBtns, Dock.Right);
        btnPanel.Children.Add(rightBtns);
        var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 10, 0) };
        cancelBtn.SetResourceReference(StyleProperty, "StandardButtonStyle");
        cancelBtn.Click += (s, ev) => dialog.Close();
        var okBtn = new Button { Content = Framework.Lang.T("common.save"), Padding = new Thickness(16, 8, 16, 8) };
        okBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        okBtn.Click += async (s, ev) =>
        {
            // 校验：模板名称必填；每个数据点位需有选择器内容与目标网址
            bool valid = !string.IsNullOrWhiteSpace(nameBox.Text);
            if (valid)
            {
                foreach (var en in entries)
                {
                    if (string.IsNullOrWhiteSpace(en.SelectorBox.Text) ||
                        string.IsNullOrWhiteSpace(en.UrlBox.Text))
                    {
                        valid = false;
                        break;
                    }
                }
            }
            if (!valid)
            {
                MessageBox.Show(Framework.Lang.T("data.templatePointValidation"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 收集数据点位（刷新间隔解析失败回退 60，最低 10 秒，与旧版一致）
            var selectors = new List<TemplateSelector>(entries.Count);
            foreach (var en in entries)
            {
                int interval = 60;
                int.TryParse(en.IntervalBox.Text, out interval);
                if (interval < 10) interval = 10;
                selectors.Add(new TemplateSelector
                {
                    VarKey = en.VarBox.Text.Trim(),
                    TargetUrl = en.UrlBox.Text.Trim(),
                    Selector = en.SelectorBox.Text.Trim(),
                    SelectorType = (en.TypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "xpath",
                    RefreshIntervalSeconds = interval,
                    ExtractRegex = NullIfEmpty(en.RegexBox.Text),
                    ExtractFormat = NullIfEmpty(en.FormatBox.Text)
                });
            }

            var first = selectors[0];
            double ParseSize(string s) => double.TryParse(s.Trim(), out double v) && v > 0 ? v : 0;
            var template = new Models.DataTemplate
            {
                Id = Guid.NewGuid().ToString(),
                Name = nameBox.Text.Trim(),
                Description = descBox.Text.Trim(),
                Category = categoryBox.Text.Trim(),
                // 看板显示内容格式（模板级样式）
                ValueFormat = NullIfEmpty(fmtBox.Text),
                LabelColor = labelHexBox.Text.Trim(),
                LabelFontSize = ParseSize(labelSizeBox.Text),
                LabelBold = labelBoldCheck.IsChecked == true,
                ValueColor = valueHexBox.Text.Trim(),
                ValueFontSize = ParseSize(valueSizeBox.Text),
                ValueBold = valueBoldCheck.IsChecked == true,
                HorizontalAlignment = alignCombo.SelectedIndex switch { 1 => "Center", 2 => "Right", _ => "" },
                // 旧版单点位字段镜像首个数据点位（旧客户端/旧逻辑仍可读首点位；目标网址无模板级输入，取首点位）
                TargetUrl = first.TargetUrl,
                Selector = first.Selector,
                SelectorType = first.SelectorType,
                RefreshIntervalSeconds = first.RefreshIntervalSeconds,
                Selectors = selectors,
                TeamId = (teamCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                TeamName = teamCombo.SelectedIndex > 0 ? (teamCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() : null
            };

            var manager = DataTemplateManager.Load();
            manager.SaveUserTemplate(template);

            // 团队模板：同步发布到后端，其他成员可在数据模板市场「团队模板」分类看到；
            // 本地已保存成功，发布失败仅提示不阻断
            if (!string.IsNullOrEmpty(template.TeamId))
            {
                okBtn.IsEnabled = false;
                var (ok, msg) = await Services.TeamService.Instance.SaveTeamTemplateAsync(template);
                okBtn.IsEnabled = true;
                if (!ok)
                    MessageBox.Show(Framework.Lang.TF("data.templateSavedPublishFailed", string.IsNullOrEmpty(msg) ? Framework.Lang.T("common.networkError") : msg), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            dialog.Close();
            RefreshTemplateList();
        };
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(okBtn);
        panel.Children.Add(btnPanel);

        // 条目多时可滚动
        dialog.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        dialog.ShowDialog();
    }
}
