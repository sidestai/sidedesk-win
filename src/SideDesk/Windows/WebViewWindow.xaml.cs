using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace SideDesk.Windows;

/// <summary>
/// 通用网页窗口：内嵌 WebView2 加载任意 URL（独立窗口，供通知 open_webview 动作等场景调用）。
/// 可选启用页内悬浮分享按钮（#57）：右下角单一"分享"，点击后面板自底向上展开——
/// 复制固定第一项（最顶），IM 渠道按本机进程检测随后；动作经 WebMessage 回宿主执行
/// （剪贴板/scheme 唤起/窗口前台），规划逻辑见 WebShareService。
/// </summary>
public partial class WebViewWindow : Window
{
    private readonly string _url;
    private readonly bool _enableFloatBar;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>
    /// 创建通用网页窗口
    /// </summary>
    /// <param name="url">要加载的网址</param>
    /// <param name="title">窗口标题（默认"网页"）</param>
    /// <param name="enableFloatBar">是否注入页内悬浮复制/分享按钮（默认否）</param>
    public WebViewWindow(string url, string? title = null, bool enableFloatBar = false)
    {
        InitializeComponent();
        _url = url;
        _enableFloatBar = enableFloatBar;
        Title = title ?? Framework.Lang.T("common.web");
        SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this);
        Loaded += WebViewWindow_Loaded;
    }

    private async void WebViewWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await webView.EnsureCoreWebView2Async(await SideDesk.Services.WebView2Shared.GetAsync());
            var core = webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;

            if (_enableFloatBar)
            {
                core.WebMessageReceived += Core_WebMessageReceived;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    SideDesk.Services.WebShareService.BuildInjectionScript(
                        // "复制链接"中文键已映射 nativePanel.copyLink，按 keymap 唯一原则复用既有键
                        Framework.Lang.T("nativePanel.copyLink"), Framework.Lang.T("common.share")));
            }

            core.Navigate(_url);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[WebViewWindow] WebView2 init failed: {ex.Message}");
            MessageBox.Show(Framework.Lang.TF("common.webview2InitializationFailed", ex.Message), Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>页内悬浮按钮的消息处理：copy / shareMenu / share 三类，均在 UI 线程到达。</summary>
    private async void Core_WebMessageReceived(object? sender,
        Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            var core = webView.CoreWebView2;
            var url = core.Source?.ToString() ?? _url;

            switch (type)
            {
                case "copy":
                    Clipboard.SetText(url);
                    await InvokeFloatBarAsync(core, "toast",
                        JsonSerializer.Serialize(Framework.Lang.T("webpopup.copied")));
                    break;

                case "shareMenu":
                    var channels = SideDesk.Services.WebShareService.GetAvailableChannels();
                    if (channels.Count == 0)
                    {
                        // 无在跑渠道：面板仍展示（复制固定第一项），另 toast 说明为何没有 IM 渠道
                        await InvokeFloatBarAsync(core, "toast",
                            JsonSerializer.Serialize(Framework.Lang.T("webpopup.noRunningApp")));
                    }
                    // 渠道列表宿主侧实时检测后回填（进程状态随时变化，不烘焙进注入脚本）
                    var payload = JsonSerializer.Serialize(channels.ConvertAll(c => new
                    {
                        id = c.Id,
                        name = Framework.Lang.T(c.NameKey),
                        emoji = c.Emoji
                    }));
                    await InvokeFloatBarAsync(core, "showChannels", payload);
                    break;

                case "share":
                    var id = root.TryGetProperty("id", out var i) ? i.GetString() : null;
                    // 页面标题参与分享文本（钉钉/飞书卡片感更好），取不到就用 URL
                    string pageTitle = url;
                    try
                    {
                        var titleJson = await core.ExecuteScriptAsync("document.title");
                        var titleText = JsonSerializer.Deserialize<string>(titleJson);
                        if (!string.IsNullOrWhiteSpace(titleText)) pageTitle = titleText;
                    }
                    catch { /* 标题取失败不阻塞分享 */ }
                    var plan = id == null ? null : SideDesk.Services.WebShareService.PlanShare(id, pageTitle, url);
                    if (plan == null)
                    {
                        await InvokeFloatBarAsync(core, "toast",
                            JsonSerializer.Serialize(Framework.Lang.T("webpopup.shareFailed")));
                        break;
                    }
                    ExecuteSharePlan(plan);
                    // 首参保持字面 "[WebShare]" 开头的非插值写法：check-registry 按该模式识别日志分类
                    Framework.RuntimeLog.Info("[WebShare] channel=" + id + " url=" + url + " scheme=" + (plan.LaunchUri != null));
                    await InvokeFloatBarAsync(core, "toast",
                        JsonSerializer.Serialize(Framework.Lang.TF(plan.HintKey, plan.HintArg)));
                    break;
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[WebViewWindow] float bar message failed: {ex.Message}");
        }
    }

    /// <summary>执行分享规划：剪贴板 → scheme 启动（失败回退窗口前台）。</summary>
    private void ExecuteSharePlan(SideDesk.Services.WebShareService.SharePlan plan)
    {
        if (!string.IsNullOrEmpty(plan.CopyText))
        {
            try { Clipboard.SetText(plan.CopyText); } catch { /* 剪贴板被占用不阻塞唤起 */ }
        }
        if (!string.IsNullOrEmpty(plan.LaunchUri))
        {
            try
            {
                Process.Start(new ProcessStartInfo(plan.LaunchUri) { UseShellExecute = true });
                return;
            }
            catch { /* scheme 未注册/被拒 → 回退按进程名找窗口前台 */ }
        }
        ForegroundFirstWindow(plan.ForegroundProcess);
    }

    /// <summary>按进程名找第一个有可见主窗口的实例并前台（微信/QQ 无 scheme 唤起时的通路）。</summary>
    private static void ForegroundFirstWindow(string[]? processNames)
    {
        if (processNames == null) return;
        foreach (var name in processNames)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    if (p.MainWindowHandle != IntPtr.Zero)
                    {
                        SetForegroundWindow(p.MainWindowHandle);
                        return;
                    }
                }
            }
            catch { /* 枚举失败试下一个别名 */ }
        }
    }

    /// <summary>调用页内悬浮条方法（toast/showChannels），窗口已离开页面时静默。</summary>
    private static async System.Threading.Tasks.Task InvokeFloatBarAsync(
        Microsoft.Web.WebView2.Core.CoreWebView2 core, string method, string jsonArg)
    {
        await core.ExecuteScriptAsync($"window.__sdFloatBar && window.__sdFloatBar.{method}({jsonArg});");
    }
}
