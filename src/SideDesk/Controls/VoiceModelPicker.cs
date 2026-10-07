using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.Controls;

/// <summary>
/// 语音面板模型选择器（#71）：按住说话按钮上方的一行"当前模型"，点击向上弹出选择器——
/// 两段式（#119 用户反馈整改）：已配置模型扁平列出（内置+自定义合并、当前选中必在内）/ 分割线 / "添加自定义模型"。
/// 选中即持久化（Composition.AppContainer.Resolve<AIConfigService>().SelectModel），chat 路径按选中模型下发。
/// 主题（#80 用户反馈修复）：Popup 内容**不在视觉树上**——前景继承断链（文字落系统默认黑，
/// 深色主题下看不清）且静态取色不随主题切换。故所有颜色一律 SetResourceReference（动态资源引用），
/// 文本元素显式挂主题前景，不依赖继承。
/// </summary>
public static class VoiceModelPicker
{
    private static Popup? _popup;
    // 当前模型行标签的弱引用：语言切换时刷新（静态事件 + 静态处理器 + 弱引用 = 不泄漏）
    private static WeakReference? _currentLabel;

    /// <summary>构建"当前模型"行（插入语音按钮上方；onChanged 在切换后回调用于刷新）。</summary>
    public static FrameworkElement CreateRow(Action? onChanged = null)
    {
        var text = new TextBlock
        {
            Text = CurrentModelLabel(),
            FontSize = Services.ThemeTokens.FontSize(10),
            Opacity = 0.9,
            TextAlignment = TextAlignment.Center,
        };
        // 语言切换（#150）：C# 构建的行不随 {l:T} 刷新——静态弱引用处理器补齐
        Framework.Lang.Changed -= RefreshCurrentLabel;
        _currentLabel = new WeakReference(text);
        Framework.Lang.Changed += RefreshCurrentLabel;
        // 面板底色上的普通文本，用主题正文色（原 BrushAccentText=白是给蓝底按钮配的，浅色主题下会看不见）
        text.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
        var row = new Border
        {
            Background = Brushes.Transparent,
            // 窄面板留白从 12 收到 2：侧栏最窄 ~97px，12+12 会把模型名挤到面板右缘外截断
            Padding = new Thickness(2, 3, 2, 3),
            Cursor = Cursors.Hand,
            Child = text,
        };
        row.MouseLeftButtonUp += (_, _) => TogglePopup(row, text, onChanged);
        return row;
    }

    /// <summary>当前选中模型的展示（#81：去掉"模型："前缀，直接 logo+简写，如 🐋 DS 4.1 FLASH）。</summary>
    internal static string CurrentModelLabel()
    {
        var cfg = Composition.AppContainer.Resolve<AIConfigService>().GetConfig();
        var model = Composition.AppContainer.Resolve<AIConfigService>().SupportedModels.Find(m => m.Id == cfg.SelectedModelId);
        if (model != null) return ModelDisplay.Display(model);
        var name = Composition.AppContainer.Resolve<AIConfigService>().GetCustomModels().FirstOrDefault()?.Name;
        return string.IsNullOrEmpty(name)
            ? Framework.Lang.T("voice.model.none")
            : name!;
    }

    private static void RefreshCurrentLabel()
    {
        if (_currentLabel?.Target is TextBlock tb) tb.Text = CurrentModelLabel();
    }

    private static void TogglePopup(FrameworkElement anchor, TextBlock label, Action? onChanged)
    {
        if (_popup is { IsOpen: true })
        {
            _popup.IsOpen = false;
            return;
        }
        var panel = BuildPanel(label, onChanged, () => _popup!.IsOpen = false);
        var card = new Border
        {
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
        };
        // 动态资源引用：主题/自定义 JSON 主题切换时实时跟随（静态 FindResource 是快照，不跟随）
        card.SetResourceReference(Border.BackgroundProperty, "BrushDialogBG");
        card.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");
        card.BorderThickness = new Thickness(1);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        _popup = new Popup
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Top, // 上拉
            StaysOpen = false,
            AllowsTransparency = true,
            Child = card,
        };
        _popup.IsOpen = true;
    }

    /// <summary>构建两段式面板（#119）：已配置模型扁平列出 / 分割线 / 添加自定义模型。</summary>
    internal static StackPanel BuildPanel(TextBlock label, Action? onChanged, Action close)
    {
        var panel = new StackPanel { Orientation = Orientation.Vertical, MinWidth = 220 };

        // ① 已配置的模型（内置+自定义扁平合并；自定义可删）——顶部行显示的当前选中必在内
        var configured = ConfiguredListForPicker();
        if (configured.Count == 0)
            panel.Children.Add(HintText("voice.model.none"));
        foreach (var m in configured)
            panel.Children.Add(ModelRow(m, label, onChanged, close, deletable: m.Region == "custom"));

        // ② 分割线
        var sep = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
        sep.SetResourceReference(Border.BackgroundProperty, "BrushBorder");
        panel.Children.Add(sep);

        // ③ 分割线下唯一入口：添加自定义模型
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
                Composition.AppContainer.Resolve<AIConfigService>().SelectModel(dlg.Saved.Id);
                label.Text = CurrentModelLabel();
                onChanged?.Invoke();
            }
        };
        panel.Children.Add(add);
        return panel;
    }

    /// <summary>
    /// 选择器展示列表（#119）：复用 GetConfiguredModels()（已配 Key、按预设顺序、语言过滤），
    /// 再兜底把**当前选中**补进去——顶部行显示的就是它，若其 Key 恰好缺失被过滤掉，
    /// 列表里反而找不到当前模型，看起来像"丢了"。
    /// </summary>
    internal static List<AIModelInfo> ConfiguredListForPicker()
    {
        var list = Composition.AppContainer.Resolve<AIConfigService>().GetConfiguredModels();
        var sel = Composition.AppContainer.Resolve<AIConfigService>().GetSelectedModel();
        if (sel != null && list.All(m => m.Id != sel.Id))
            list.Insert(0, sel);
        return list;
    }

    private static FrameworkElement ModelRow(AIModelInfo model, TextBlock label, Action? onChanged, Action close, bool deletable)
    {
        var selected = Composition.AppContainer.Resolve<AIConfigService>().GetConfig().SelectedModelId == model.Id;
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
                Composition.AppContainer.Resolve<AIConfigService>().RemoveCustomModel(model.Id);
                label.Text = CurrentModelLabel();
                onChanged?.Invoke();
                close();
            };
            DockPanel.SetDock(del, Dock.Right);
            grid.Children.Add(del);
        }

        // Popup 不在视觉树 → 前景必须显式挂动态资源（继承断链，见类注释）
        var name = new TextBlock
        {
            Text = (selected ? "✓ " : "　") + ModelDisplay.Short(model),
            FontSize = Services.ThemeTokens.FontSize(12),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, selected ? "BrushAccent" : "BrushTextMain");

        // 品牌图标走矢量（红线：图标禁 emoji）；选中行图标随强调色（动态资源，同类纪律）
        var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var brandIcon = ModelDisplay.Icon(model, 12);
        if (brandIcon != null)
        {
            brandIcon.Margin = new Thickness(0, 0, 4, 0);
            if (selected)
                brandIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "BrushAccent");
            rowPanel.Children.Add(brandIcon);
        }
        rowPanel.Children.Add(name);
        grid.Children.Add(rowPanel);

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
            Composition.AppContainer.Resolve<AIConfigService>().SelectModel(model.Id);
            label.Text = CurrentModelLabel();
            onChanged?.Invoke();
            close();
        };
        return row;
    }

    private static TextBlock HintText(string key)
    {
        var t = new TextBlock
        {
            Text = Framework.Lang.T(key),
            FontSize = Services.ThemeTokens.FontSize(10),
            Opacity = 0.55,
            Margin = new Thickness(6, 2, 6, 2),
            TextWrapping = TextWrapping.Wrap,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
        return t;
    }
}
