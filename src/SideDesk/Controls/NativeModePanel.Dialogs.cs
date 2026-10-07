// #368 取色快照豁免：本文件为数据看板「数据项样式编辑」弹窗（Show 即弃），
// 取色快照有意为之，不随换肤刷新
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.Framework;

namespace SideDesk.Controls
{
    public partial class NativeModePanel
    {
        /// <summary>数据项样式编辑弹窗</summary>
        private bool ShowDashboardItemStyleDialog(DataDashboardItem dashItem)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editStylePrefix") + dashItem.Label,
                Width = 360,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Owner = Window.GetWindow(this)
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(20) };

            // 标题
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.editDataBlockStyle"),
                FontWeight = FontWeights.Bold,
                FontSize = FS(15),
                Margin = new Thickness(0, 0, 0, 16),
                Foreground = (Brush)FindResource("BrushTextMain")
            });

            var textBoxStyle = (Style)FindResource("GlobalTextBoxStyle");
            var comboStyle = (Style)FindResource("GlobalComboBoxStyle");

            var presetColors = new[]
            {
                "#FFFFFF", "#CCCCCC", "#999999", "#666666", "#333333", "#000000",
                "#E74C3C", "#E67E22", "#F39C12", "#F1C40F", "#2ECC71", "#1ABC9C",
                "#3498DB", "#2980B9", "#9B59B6", "#8E44AD", "#34495E", "#1A1A2E"
            };

            string? labelSelectedColor = dashItem.LabelColor;
            string? valueSelectedColor = dashItem.ValueColor;

            // 构建颜色选择器控件（色块按钮 + 弹出预设色板 + 手动输入）
            (Border swatchBtn, TextBox hexBox) BuildColorPicker(string? currentColor)
            {
                // 右侧 hex 输入框（先声明，供 popup 回调使用）
                var hexBox = new TextBox { Text = currentColor ?? "", Style = textBoxStyle, Width = 110 };

                // 色块按钮（包一层容器作为 Popup PlacementTarget，避免逻辑树冲突）
                var swatchWrapper = new Border { Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0) };
                var swatch = new Border
                {
                    Width = 28, Height = 28,
                    CornerRadius = Services.ThemeTokens.Radius(4),
                    BorderBrush = (Brush)FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                swatchWrapper.Child = swatch;

                void UpdateSwatch()
                {
                    if (string.IsNullOrEmpty(currentColor))
                        swatch.Background = (Brush)FindResource("BrushInputBG");
                    else
                    {
                        try { swatch.Background = (SolidColorBrush)new BrushConverter().ConvertFrom(currentColor)!; }
                        catch { swatch.Background = (Brush)FindResource("BrushInputBG"); } // 静默: 色值解析失败即回落到字段底色
                    }
                }
                UpdateSwatch();

                // 弹出色板
                var popup = new System.Windows.Controls.Primitives.Popup
                {
                    PlacementTarget = swatchWrapper,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                    AllowsTransparency = true,
                    StaysOpen = false
                };
                var pickerPanel = new Border
                {
                    Background = (Brush)FindResource("BrushDialogBG"),
                    BorderBrush = (Brush)FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8)
                };
                var pickerContent = new StackPanel();
                var colorGrid = new WrapPanel { Width = 180 };
                foreach (var c in presetColors)
                {
                    var cell = new Border
                    {
                        Width = 24, Height = 24,
                        Margin = new Thickness(2),
                        CornerRadius = Services.ThemeTokens.Radius(3),
                        Background = (SolidColorBrush)new BrushConverter().ConvertFrom(c)!,
                        BorderBrush = Brushes.Transparent,
                        BorderThickness = new Thickness(2),
                        Cursor = Cursors.Hand
                    };
                    cell.MouseLeftButtonUp += (s, e) =>
                    {
                        currentColor = c;
                        hexBox.Text = c;
                        UpdateSwatch();
                        popup.IsOpen = false;
                    };
                    colorGrid.Children.Add(cell);
                }
                pickerContent.Children.Add(colorGrid);

                // 自定义颜色输入
                var customDock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                var customLabel = new TextBlock { Text = Framework.Lang.T("settings.custom"), VerticalAlignment = VerticalAlignment.Center, FontSize = Services.ThemeTokens.FontSize(11) };
                DockPanel.SetDock(customLabel, Dock.Left);
                customDock.Children.Add(customLabel);
                var customBox = new TextBox { Width = 100, FontSize = Services.ThemeTokens.FontSize(11), Style = textBoxStyle };
                customDock.Children.Add(customBox);
                var applyBtn = new Button
                {
                    Content = Framework.Lang.T("common.apps"), FontSize = FS(10), Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(4, 0, 0, 0),
                    Style = (Style)FindResource("GhostButtonStyle")
                };
                applyBtn.Click += (s, e) =>
                {
                    var txt = customBox.Text.Trim();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        currentColor = txt;
                        hexBox.Text = txt;
                        UpdateSwatch();
                    }
                };
                DockPanel.SetDock(applyBtn, Dock.Right);
                customDock.Children.Add(applyBtn);
                pickerContent.Children.Add(customDock);
                pickerPanel.Child = pickerContent;

                popup.Child = pickerPanel;

                swatch.MouseLeftButtonUp += (s, e) => { popup.IsOpen = !popup.IsOpen; };

                hexBox.TextChanged += (s, e) =>
                {
                    currentColor = hexBox.Text.Trim();
                    UpdateSwatch();
                };

                // 不添加到任何父容器，由调用方负责布局
                return (swatchWrapper, hexBox);
            }

            // 标题（颜色 + 字号 + 粗体 同一行）
            var labelRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var labelRowLabel = new TextBlock { Text = Framework.Lang.T("common.titleLabel"), Width = 50, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(labelRowLabel, Dock.Left);
            labelRow.Children.Add(labelRowLabel);
            var (labelSwatch, labelHexBox) = BuildColorPicker(labelSelectedColor);
            labelRow.Children.Add(labelSwatch);
            labelRow.Children.Add(labelHexBox);
            var labelSizeBox = new TextBox
            {
                Text = dashItem.LabelFontSize > 0 ? dashItem.LabelFontSize.ToString() : "12",
                Style = textBoxStyle, Width = 70, Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(labelSizeBox, Dock.Right);
            labelRow.Children.Add(labelSizeBox);
            var labelBoldCheck = new CheckBox
            {
                Content = Framework.Lang.T("common.bold"), IsChecked = dashItem.LabelBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource("DarkCheckBoxStyle"),
                ToolTip = Framework.Lang.T("nativePanel.titleTextBold")
            };
            DockPanel.SetDock(labelBoldCheck, Dock.Right);
            labelRow.Children.Add(labelBoldCheck);
            root.Children.Add(labelRow);

            // 数据（颜色 + 字号 + 粗体 同一行）
            var valueRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var valueRowLabel = new TextBlock { Text = Framework.Lang.T("common.data"), Width = 50, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(valueRowLabel, Dock.Left);
            valueRow.Children.Add(valueRowLabel);
            var (valueSwatch, valueHexBox) = BuildColorPicker(valueSelectedColor);
            valueRow.Children.Add(valueSwatch);
            valueRow.Children.Add(valueHexBox);
            var valueSizeBox = new TextBox
            {
                Text = dashItem.ValueFontSize > 0 ? dashItem.ValueFontSize.ToString() : "16",
                Style = textBoxStyle, Width = 70, Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(valueSizeBox, Dock.Right);
            valueRow.Children.Add(valueSizeBox);
            var valueBoldCheck = new CheckBox
            {
                Content = Framework.Lang.T("common.bold"), IsChecked = dashItem.ValueBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource("DarkCheckBoxStyle"),
                ToolTip = Framework.Lang.T("nativePanel.valueTextBold")
            };
            DockPanel.SetDock(valueBoldCheck, Dock.Right);
            valueRow.Children.Add(valueBoldCheck);
            root.Children.Add(valueRow);

            // 水平对齐
            var alignDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var alignLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.horizontalAlignmentLabel"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(alignLabel, Dock.Left);
            alignDock.Children.Add(alignLabel);
            var alignCombo = new ComboBox { Style = comboStyle };
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.alignLeft"));
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.center"));
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.alignRight"));
            alignCombo.SelectedIndex = dashItem.HorizontalAlignment switch
            {
                "Center" => 1,
                "Right" => 2,
                _ => 0
            };
            alignDock.Children.Add(alignCombo);
            root.Children.Add(alignDock);

            // 值格式（可选）：{0} 或「变量」代表值，如 你好：{0}
            var fmtDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var fmtLabel = new TextBlock { Text = Framework.Lang.T("cloudDrive.formatLabel"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(fmtLabel, Dock.Left);
            fmtDock.Children.Add(fmtLabel);
            var fmtBox = new TextBox { Text = dashItem.ValueFormat ?? "", Style = textBoxStyle };
            fmtDock.Children.Add(fmtBox);
            root.Children.Add(fmtDock);
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.valueFormatHint"),
                FontSize = Services.ThemeTokens.FontSize(11),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(70, 0, 0, 16)
            });

            // 提示
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.colorSwatchHint"),
                FontSize = Services.ThemeTokens.FontSize(11),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                dashItem.LabelColor = labelHexBox.Text.Trim();
                dashItem.ValueColor = valueHexBox.Text.Trim();
                if (double.TryParse(labelSizeBox.Text.Trim(), out double ls) && ls > 0) dashItem.LabelFontSize = ls;
                else dashItem.LabelFontSize = Services.ThemeTokens.FontSize(0);
                if (double.TryParse(valueSizeBox.Text.Trim(), out double vs) && vs > 0) dashItem.ValueFontSize = vs;
                else dashItem.ValueFontSize = Services.ThemeTokens.FontSize(0);
                dashItem.LabelBold = labelBoldCheck.IsChecked ?? false;
                dashItem.ValueBold = valueBoldCheck.IsChecked ?? false;
                dashItem.HorizontalAlignment = alignCombo.SelectedIndex switch
                {
                    1 => "Center",
                    2 => "Right",
                    _ => ""
                };
                dashItem.ValueFormat = fmtBox.Text.Trim();
                _configManager?.Save();
                dialog.DialogResult = true;
            };
            cancelBtn.Click += (s, e) => dialog.Close();
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            return dialog.ShowDialog() == true;
        }
    }
}
