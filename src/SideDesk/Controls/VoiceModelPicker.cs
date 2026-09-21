using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 语音面板模型选择器（#71）：按住说话按钮上方的一行"当前模型"，点击向上弹出选择器——
/// 三段式：微屏提供的 API（内置预设，已配 Key 的）/ 分割线 / 已添加自定义模型列表 / 底部"添加自定义模型"。
/// 选中即持久化（AIConfigManager.SelectModel），chat 路径按选中模型下发。
/// 独立控件文件（守红线 #8，不再膨胀 NativeModePanel）。
/// </summary>
public static class VoiceModelPicker
{
    private static Popup? _popup;

    /// <summary>构建"当前模型"行（插入语音按钮上方；onChanged 在切换后回调用于刷新）。</summary>
    public static FrameworkElement CreateRow(Action? onChanged = null)
    {
        var text = new TextBlock
        {
            Text = CurrentModelLabel(),
            FontSize = 10,
            Opacity = 0.9,
            TextAlignment = TextAlignment.Center,
        };
        var row = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(12, 3, 12, 3),
            Cursor = Cursors.Hand,
            Child = text,
            ToolTip = Framework.Lang.T("voice.model.providedApi"),
        };
        row.MouseLeftButtonUp += (_, _) => TogglePopup(row, text, onChanged);
        return row;
    }

    /// <summary>当前选中模型的展示名（未配置时给出提示文案）。</summary>
    internal static string CurrentModelLabel()
    {
        var cfg = AIConfigManager.GetConfig();
        var model = AIConfigManager.SupportedModels.Find(m => m.Id == cfg.SelectedModelId);
        var name = model?.Name;
        if (string.IsNullOrEmpty(name))
            name = AIConfigManager.GetCustomModels().FirstOrDefault()?.Name;
        return string.IsNullOrEmpty(name)
            ? Framework.Lang.T("voice.model.none")
            : Framework.Lang.TF("voice.model.current", name!);
    }

    private static void TogglePopup(FrameworkElement anchor, TextBlock label, Action? onChanged)
    {
        if (_popup is { IsOpen: true })
        {
            _popup.IsOpen = false;
            return;
        }
        var panel = BuildPanel(label, onChanged, () => _popup!.IsOpen = false);
        _popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Top, // 上拉
            StaysOpen = false,
            AllowsTransparency = true,
            Child = new Border
            {
                Background = (Brush)Application.Current.FindResource("BrushDialogBG"),
                BorderBrush = (Brush)Application.Current.FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                MaxHeight = 420,
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel },
            },
        };
        _popup.IsOpen = true;
    }

    /// <summary>构建三段式面板（纯构建，便于单测断言段结构）。</summary>
    internal static StackPanel BuildPanel(TextBlock label, Action? onChanged, Action close)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, MinWidth = 220 };

        // ① 微屏提供的 API（内置；已配 Key 的可直接选）
        panel.Children.Add(SectionHeader("voice.model.providedApi"));
        var builtins = AIConfigManager.GetBuiltinModels().Where(m => AIConfigManager.IsProviderConfigured(m.Id)).ToList();
        if (builtins.Count == 0)
            panel.Children.Add(HintText("voice.model.noBuiltin"));
        foreach (var m in builtins)
            panel.Children.Add(ModelRow(m, label, onChanged, close, deletable: false));

        // ② 分割线
        panel.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(0, 6, 0, 6),
            Background = (Brush)Application.Current.FindResource("BrushBorder"),
        });

        // ③ 已添加自定义模型
        panel.Children.Add(SectionHeader("voice.model.customList"));
        var customs = AIConfigManager.GetCustomModels();
        if (customs.Count == 0)
            panel.Children.Add(HintText("voice.model.noCustom"));
        foreach (var m in customs)
            panel.Children.Add(ModelRow(m, label, onChanged, close, deletable: true));

        // ④ 底部：添加自定义模型
        var add = new Button
        {
            Content = Framework.Lang.T("voice.model.addCustom"),
            Style = (Style)Application.Current.FindResource("GhostButtonStyle"),
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(10, 5, 10, 5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
        };
        add.Click += (_, _) =>
        {
            close();
            var dlg = new Views.AddCustomModelDialog { Owner = Application.Current.MainWindow };
            if (dlg.ShowDialog() == true && dlg.Saved != null)
            {
                AIConfigManager.SelectModel(dlg.Saved.Id);
                label.Text = CurrentModelLabel();
                onChanged?.Invoke();
            }
        };
        panel.Children.Add(add);
        return panel;
    }

    private static FrameworkElement ModelRow(AIModelInfo model, TextBlock label, Action? onChanged, Action close, bool deletable)
    {
        var selected = AIConfigManager.GetConfig().SelectedModelId == model.Id;
        var grid = new DockPanel { LastChildFill = true };

        if (deletable)
        {
            var del = new Button
            {
                Content = "✕",
                Style = (Style)Application.Current.FindResource("GhostButtonStyle"),
                Padding = new Thickness(4, 0, 4, 0),
                Opacity = 0.6,
                Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("common.delete"),
            };
            del.Click += (_, e) =>
            {
                e.Handled = true;
                AIConfigManager.RemoveCustomModel(model.Id);
                label.Text = CurrentModelLabel();
                onChanged?.Invoke();
                close();
            };
            DockPanel.SetDock(del, Dock.Right);
            grid.Children.Add(del);
        }

        var name = new TextBlock
        {
            Text = (selected ? "✓ " : "　") + model.Name,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)Application.Current.FindResource(selected ? "BrushAccent" : "BrushTextMain"),
        };
        grid.Children.Add(name);

        var row = new Border
        {
            Padding = new Thickness(6, 4, 6, 4),
            Cursor = Cursors.Hand,
            CornerRadius = new CornerRadius(4),
            Child = grid,
            Background = Brushes.Transparent,
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            AIConfigManager.SelectModel(model.Id);
            label.Text = CurrentModelLabel();
            onChanged?.Invoke();
            close();
        };
        return row;
    }

    private static TextBlock SectionHeader(string key) => new()
    {
        Text = Framework.Lang.T(key),
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        Opacity = 0.75,
        Margin = new Thickness(6, 2, 6, 2),
    };

    private static TextBlock HintText(string key) => new()
    {
        Text = Framework.Lang.T(key),
        FontSize = 10,
        Opacity = 0.55,
        Margin = new Thickness(6, 2, 6, 2),
        TextWrapping = TextWrapping.Wrap,
    };
}
