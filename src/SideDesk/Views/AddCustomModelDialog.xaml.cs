using System.Windows;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.Views;

/// <summary>
/// 添加自定义模型对话框（#71）：名称 / Base URL / 模型 ID / API Key。
/// 保存即持久化（Composition.AppContainer.Resolve<AIConfigService>().AddOrUpdateCustomModel → CustomModels 列表，重启不丢）。
/// </summary>
public partial class AddCustomModelDialog : Window
{
    /// <summary>保存成功后的模型定义（供调用方选中）。</summary>
    public AIModelInfo? Saved { get; private set; }

    public AddCustomModelDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => App.UpdateWindowDwmTheme(this);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = nameBox.Text.Trim();
        var baseUrl = baseUrlBox.Text.Trim();
        var modelId = modelIdBox.Text.Trim();
        var apiKey = apiKeyBox.Text.Trim();
        if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(modelId) || string.IsNullOrEmpty(apiKey))
        {
            statusText.Text = Framework.Lang.T("voice.model.needAllFields");
            return;
        }
        Saved = Composition.AppContainer.Resolve<AIConfigService>().AddOrUpdateCustomModel(new AIModelInfo
        {
            Name = string.IsNullOrEmpty(name) ? modelId : name,
            ApiBaseUrl = baseUrl,
            DefaultModelId = modelId,
            Region = "custom",
        }, apiKey);
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
