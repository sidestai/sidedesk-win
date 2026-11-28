using System.Windows;

namespace SideDesk.Windows;

/// <summary>
/// 插件编辑器窗口：内嵌 WebView2 加载前端插件编辑器页面
/// 通过 WebSocket (127.0.0.1:19191) 与宿主通信完成本地编译
/// </summary>
public partial class PluginEditorWindow : Window
{
    /// <summary>前端编辑器页面基础地址（基址统一在 Constants.URLs.ServerBaseUrl）</summary>
    private static readonly string EditorBaseUrl = Constants.URLs.FrontendBaseUrl + "/#/plugin-editor";

    public PluginEditorWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this);
        Loaded += PluginEditorWindow_Loaded;
    }

    private async void PluginEditorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await webView.EnsureCoreWebView2Async(await SideDesk.Services.WebView2Shared.GetAsync());
            webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            webView.CoreWebView2.Settings.IsStatusBarEnabled = false;

            // 拼接 token 参数，供前端页面用于后端 API 认证；theme 传递宿主当前主题（dark/light）、lang 传递宿主当前语言（zh/en）
            var app = (App)Application.Current;
            var token = app.AppSettings.AccountToken ?? "";
            var url = $"{EditorBaseUrl}?token={Uri.EscapeDataString(token)}&theme={App.FrontendThemeParam}&lang={App.FrontendLangParam}&version={App.FrontendVersionParam}";
            webView.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[PluginEditor] WebView2 init failed: {ex.Message}");
            MessageBox.Show(Framework.Lang.TF("common.webview2InitializationFailed", ex.Message), Framework.Lang.T("common.pluginEditor"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
