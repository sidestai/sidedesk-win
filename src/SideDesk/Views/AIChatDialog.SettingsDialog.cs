using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Newtonsoft.Json.Linq;
using SideDesk.Services;

namespace SideDesk;

/// <summary>
/// AIChatDialog 的「AI 设置」子对话框（ADR-0011 拆 partial：从巨类主文件搬出，纯位移零行为变化）。
/// </summary>
public partial class AIChatDialog
{
    private void ShowSettingsDialog()
    {
        var dialog = new Window
        {
            Title = Framework.Lang.T("aiChat.aiSettings"),
            Width = 460,
            Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Owner = _dialog ?? _owner,
            Background = (System.Windows.Media.Brush)Application.Current.FindResource("BrushDialogBG"),
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMain")
        };
        dialog.Loaded += (s, e) => HideFromTaskbar(dialog);
        dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

        var scrollViewer = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var mainPanel = new StackPanel { Margin = new Thickness(20) };

        var cfg = Composition.AppContainer.Resolve<AIConfigService>().GetConfig();

        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.aiChatConfiguration"),
            FontSize = Services.ThemeTokens.FontSize(18),
            FontWeight = FontWeights.Bold,
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMain"),
            Margin = new Thickness(0, 0, 0, 15)
        });

        // Model Selection
        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.stepChooseProvider"),
            FontWeight = FontWeights.Bold,
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMain"),
            Margin = new Thickness(0, 10, 0, 5)
        });
        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.chooseProviderHint"),
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextSec"),
            FontSize = Services.ThemeTokens.FontSize(12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var modelCombo = new ComboBox { Height = 30, Margin = new Thickness(0, 0, 0, 15), Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle") };
        foreach (var model in Composition.AppContainer.Resolve<AIConfigService>().SupportedModels)
        {
            modelCombo.Items.Add(new ComboBoxItem { Content = GetModelDisplayContent(model), Tag = model.Id });
        }
        for (int i = 0; i < modelCombo.Items.Count; i++)
        {
            if (((ComboBoxItem)modelCombo.Items[i]).Tag.ToString() == cfg.SelectedModelId)
            {
                modelCombo.SelectedIndex = i;
                break;
            }
        }
        mainPanel.Children.Add(modelCombo);

        // API Key
        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.stepEnterApiKey"),
            FontWeight = FontWeights.Bold,
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMain"),
            Margin = new Thickness(0, 10, 0, 5)
        });
        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.apiKeyHelp"),
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextSec"),
            FontSize = Services.ThemeTokens.FontSize(12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var keyBox = new TextBox
        {
            Height = 30,
            Text = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(cfg.SelectedModelId ?? "deepseek"),
            Margin = new Thickness(0, 0, 0, 15),
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle")
        };
        mainPanel.Children.Add(keyBox);

        // 切换服务商时加载该服务商已配置的 Key（未配置显示空）
        modelCombo.SelectionChanged += (s, e) =>
        {
            var sel = modelCombo.SelectedItem as ComboBoxItem;
            if (sel != null) keyBox.Text = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(sel.Tag?.ToString() ?? string.Empty);
        };

        // Custom Model ID
        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.stepCustomModelId"),
            FontWeight = FontWeights.Bold,
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMain"),
            Margin = new Thickness(0, 10, 0, 5)
        });
        mainPanel.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = Framework.Lang.T("aiChat.customModelIdHint"),
            Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextSec"),
            FontSize = Services.ThemeTokens.FontSize(12),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var customBox = new TextBox
        {
            Height = 30,
            Text = cfg.CustomModelId ?? "",
            Margin = new Thickness(0, 0, 0, 20),
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle")
        };
        mainPanel.Children.Add(customBox);

        // Buttons
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        var saveBtn = new Button { Content = Framework.Lang.T("common.save"), Width = 80, MinHeight = 32, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
        var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 80, MinHeight = 32, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
        btnPanel.Children.Add(saveBtn);
        btnPanel.Children.Add(cancelBtn);
        mainPanel.Children.Add(btnPanel);

        scrollViewer.Content = mainPanel;
        dialog.Content = scrollViewer;

        saveBtn.Click += (s, ev) =>
        {
            var selected = modelCombo.SelectedItem as ComboBoxItem;
            cfg.SelectedModelId = selected?.Tag?.ToString() ?? "deepseek";
            // Key 按服务商保存；清空视为未配置，主下拉中隐藏
            if (cfg.ApiKeys == null) cfg.ApiKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string newKey = keyBox.Text.Trim();
            if (string.IsNullOrEmpty(newKey))
                cfg.ApiKeys.Remove(cfg.SelectedModelId);
            else
                cfg.ApiKeys[cfg.SelectedModelId] = newKey;
            cfg.ApiKey = newKey; // 同步旧版单 Key 字段
            cfg.CustomModelId = customBox.Text.Trim();
            Composition.AppContainer.Resolve<AIConfigService>().SaveConfig(cfg);

            // 重建主下拉并切换到对应模式
            if (RefreshModelCombo(cfg.SelectedModelId))
                SwitchToWebMode();
            else
                SwitchToClientMode();

            dialog.Close();
        };

        cancelBtn.Click += (s, ev) => dialog.Close();

        dialog.KeyDown += (s, ev) =>
        {
            if (ev.Key == Key.Escape)
                dialog.Close();
        };

        dialog.ShowDialog();
    }
}
