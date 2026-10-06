using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 插件市场本地桥：处理 desktxp://sidedesk/* 自定义协议请求（由 MarketWindow 的 WebView2 拦截转发），
/// 无需 WebSocket。安装/拉源码为 fire-and-forget：立即返回，完成后由宿主弹窗通知，前端轮询已装列表刷新状态。
/// 协议：desktxp://sidedesk/plugins 查询已装；/install?id=xx 安装；/edit?id=xx&amp;key=xx 拉源码。
/// <para>UI 交互（通知/编辑器/设置刷新）与登录态读取均经静态回调注入，切断 Service→UI 反向依赖。</para>
/// </summary>
public static class PluginMarketBridge
{
    /// <summary>UI 通知回调（由启动期注入）：(success, message, title)</summary>
    public static Action<bool, string, string>? ShowNotification { get; set; }

    /// <summary>打开插件编辑器回调（由启动期注入）</summary>
    public static Action? OpenPluginEditor { get; set; }

    /// <summary>刷新设置页插件列表回调（由启动期注入）</summary>
    public static Action? RefreshSettingsPluginList { get; set; }

    /// <summary>登录态 token 读取回调（由启动期注入）；返回空串表示未登录</summary>
    public static Func<string>? GetAccountToken { get; set; }

    /// <summary>
    /// 分发自定义协议请求，返回 (HTTP 状态码, JSON 响应体)。
    /// 下载地址与鉴权由宿主自行拼接（基址 Constants.URLs.ServerBaseUrl，token 取本地登录态）。
    /// </summary>
    public static (int Status, string Json) HandleScheme(string uriString)
    {
        try
        {
            var uri = new Uri(uriString);
            if (!uri.Host.Equals("sidedesk", StringComparison.OrdinalIgnoreCase))
                return (404, "{\"ok\":false,\"message\":\"unknown host\"}");

            var query = ParseQuery(uri.Query);
            var baseUrl = Constants.URLs.ServerBaseUrl;
            var token = GetAccountToken?.Invoke() ?? "";
            var authorization = string.IsNullOrEmpty(token) ? "" : "Bearer " + token;

            switch (uri.AbsolutePath.TrimEnd('/'))
            {
                case "/plugins":
                    return (200, GetInstalled());

                case "/install":
                {
                    var id = query.GetValueOrDefault("id") ?? "";
                    if (string.IsNullOrEmpty(id)) return (400, "{\"ok\":false,\"message\":\"missing id\"}");
                    Install($"{baseUrl}/api/plugin-market/download/{Uri.EscapeDataString(id)}", authorization);
                    return (200, "{\"ok\":true}");
                }

                case "/edit":
                {
                    var id = query.GetValueOrDefault("id") ?? "";
                    var key = query.GetValueOrDefault("key") ?? "";
                    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(key))
                        return (400, "{\"ok\":false,\"message\":\"missing id or key\"}");
                    EditSource(key, $"{baseUrl}/api/plugin-market/download-source/{Uri.EscapeDataString(id)}");
                    return (200, "{\"ok\":true}");
                }

                default:
                    return (404, "{\"ok\":false,\"message\":\"unknown path\"}");
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarketBridge] HandleScheme error: {ex.Message}");
            return (500, "{\"ok\":false,\"message\":\"internal error\"}");
        }
    }

    /// <summary>解析 query 参数（手动解析，避免额外依赖）</summary>
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return dict;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            dict[Uri.UnescapeDataString(pair[..idx])] = Uri.UnescapeDataString(pair[(idx + 1)..]);
        }
        return dict;
    }

    /// <summary>查询本地已安装插件（返回 JSON 字符串 [{id, version, name}]）</summary>
    public static string GetInstalled()
    {
        try
        {
            var configs = Composition.AppContainer.Resolve<PluginLoaderService>().ScanAllPluginConfigs();
            var list = configs.ConvertAll(c => new { id = c.Id, version = c.Version, name = c.Name });
            return Newtonsoft.Json.JsonConvert.SerializeObject(list);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarketBridge] GetInstalled failed: {ex.Message}");
            return "[]";
        }
    }

    /// <summary>安装/更新插件：下载 zip → 安全解压到 plugins 目录 → 热加载（fire-and-forget）</summary>
    public static void Install(string url, string authorization)
    {
        if (string.IsNullOrEmpty(url)) return;
        _ = Task.Run(() => InstallAsync(url, authorization));
    }

    /// <summary>导入本地插件 zip 包：安全解压 → 校验 plugin.json → 部署到 plugins 目录 → 热加载（fire-and-forget）</summary>
    public static void InstallFromLocalZip(string zipPath)
    {
        if (string.IsNullOrEmpty(zipPath) || !System.IO.File.Exists(zipPath)) return;
        _ = Task.Run(() => InstallFromZipFileAsync(zipPath, Framework.Lang.T("market.importPlugin")));
    }

    /// <summary>拉取开源插件源码到插件编辑器目录，并打开编辑器（fire-and-forget）</summary>
    public static void EditSource(string pluginKey, string url)
    {
        if (string.IsNullOrEmpty(pluginKey) || string.IsNullOrEmpty(url)) return;
        _ = Task.Run(() => EditSourceAsync(pluginKey, url));
    }

    // ==================== 内部实现 ====================

    private static async Task InstallAsync(string url, string authorization)
    {
        var notifyTitle = Framework.Lang.T("market.pluginMarket");
        var tempZip = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sd_market_{Guid.NewGuid():N}.zip");
        try
        {
            // 1. 流式下载插件包（付费插件需携带 Authorization 头），复用安装管线共享下载器
            await PluginInstallPipeline.DownloadHttpAsync(url, tempZip, authorization);

            // 2. 复用本地 zip 安装通用流程（解压校验 → 部署 → 加载）
            await InstallFromZipFileAsync(tempZip, notifyTitle);
        }
        catch (System.Net.Http.HttpRequestException ex) when (ex.Message.Contains("403"))
        {
            Notify(false, Framework.Lang.T("market.downloadRequiresLoginOrPurchase"), notifyTitle);
        }
        catch (System.Net.Http.HttpRequestException ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarketBridge] install failed: {ex.Message}");
            Notify(false, Framework.Lang.TF("market.pluginDownloadFailedHttp", ex.Message), notifyTitle);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarketBridge] install failed: {ex.Message}");
            Notify(false, Framework.Lang.TF("market.pluginInstallFailed", ex.Message), notifyTitle);
        }
        finally
        {
            try { if (System.IO.File.Exists(tempZip)) System.IO.File.Delete(tempZip); } catch { }
        }
    }

    /// <summary>
    /// 本地 zip 插件包通用安装流程：委托 <see cref="PluginInstallPipeline.InstallFromZipAsync"/>，
    /// SPA 路径无 hash → 跳过 sha256 校验并 Warn（保持旧协议兼容）。
    /// </summary>
    private static async Task InstallFromZipFileAsync(string zipPath, string notifyTitle)
    {
        if (!PluginInstallPipeline.VerifySha256(zipPath, null))
            Framework.RuntimeLog.Warn("[PluginMarketBridge] SPA install skipped sha256 verification (no hash in protocol)");
        // SPA 协议无 hash 字段 → expectedSha256=null 跳过校验；hostVersion 取当前宿主
        var result = await PluginInstallPipeline.InstallFromZipAsync(zipPath);
        if (result.Ok)
            Notify(true, Framework.Lang.TF("market.pluginInstalledSuccess", result.Config!.DisplayName), notifyTitle);
        else
            Notify(false, FormatError(result), notifyTitle);

        // 设置窗口若开着，同步刷新插件列表
        await PluginInstallPipeline.RunOnUiAsync(() => RefreshSettingsPluginList?.Invoke());
    }

    /// <summary>将安装失败结果格式化为用户可读消息</summary>
    private static string FormatError(PluginInstallPipeline.InstallResult result)
    {
        var msg = Framework.Lang.T(result.ErrorKey);
        return string.IsNullOrEmpty(result.ErrorDetail) ? msg : $"{msg}：{result.ErrorDetail}";
    }

    private static async Task EditSourceAsync(string pluginKey, string url)
    {
        var devBaseDir = Composition.AppContainer.Resolve<PluginBuildService>().PluginsOutputDir;
        var tempZip = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sd_market_src_{Guid.NewGuid():N}.zip");
        // 同卷暂存解压（理由同 InstallAsync）
        var stagingDir = System.IO.Path.Combine(devBaseDir, $".staging_{Guid.NewGuid():N}");
        try
        {
            await PluginInstallPipeline.DownloadHttpAsync(url, tempZip);
            PluginInstallPipeline.SafeExtractZip(tempZip, stagingDir);

            var sourceRoot = PluginInstallPipeline.FindPluginRoot(stagingDir);
            if (sourceRoot == null)
            {
                Notify(false, Framework.Lang.T("market.sourcePackageMissingManifest"), Framework.Lang.T("market.pluginMarket"));
                return;
            }

            // 与编辑器编译约定一致：目录名 = 插件 ID 的连字符替换为下划线
            var dirName = pluginKey.Replace("-", "_").Replace(" ", "_");
            var devDir = System.IO.Path.Combine(Composition.AppContainer.Resolve<PluginBuildService>().PluginsOutputDir, dirName);
            if (System.IO.Directory.Exists(devDir))
                System.IO.Directory.Delete(devDir, true);
            PluginInstallPipeline.MoveDirectory(sourceRoot, devDir);

            // 打开插件编辑器，用户在“开发项目列表”中选择该项目即可修改编译
            await PluginInstallPipeline.RunOnUiAsync(() => OpenPluginEditor?.Invoke());

            Notify(true, Framework.Lang.TF("market.sourceDownloadedOpenInEditor", dirName), Framework.Lang.T("market.pluginMarket"));
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn($"[PluginMarketBridge] failed to pull source: {ex.Message}");
            Notify(false, Framework.Lang.TF("market.sourceFetchFailed", ex.Message), Framework.Lang.T("market.pluginMarket"));
        }
        finally
        {
            try { if (System.IO.File.Exists(tempZip)) System.IO.File.Delete(tempZip); } catch { }
            try { if (System.IO.Directory.Exists(stagingDir)) System.IO.Directory.Delete(stagingDir, true); } catch { }
        }
    }

    /// <summary>安装结果宿主侧弹窗通知（fire-and-forget 模式的结果反馈）</summary>
    private static void Notify(bool success, string message, string title)
    {
        // 失败信息带 ❌ 前缀区分，ThemedMessageBox 无图标参数
        var text = success ? message : "❌ " + message;
        if (ShowNotification == null)
        {
            Framework.RuntimeLog.Warn($"[PluginMarketBridge] ShowNotification not injected; message dropped: {text}");
            return;
        }
        _ = PluginInstallPipeline.RunOnUiAsync(() => ShowNotification(success, text, title));
    }
}
