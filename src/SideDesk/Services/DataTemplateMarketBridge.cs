using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace SideDesk.Services;

/// <summary>
/// 数据模板市场本地桥：处理 desktxp://sidedesk/data-templates/* 自定义协议请求
///（由 MarketWindow 的 WebView2 拦截转发），无需 WebSocket。
/// UI 交互（配置对话框/添加卡片）经静态回调注入（由 AppBootstrap.WireUiCallbacks 装配），
/// 切断 Service→UI 反向依赖。
/// </summary>
public static class DataTemplateMarketBridge
{
    /// <summary>打开市场模板配置对话框回调（由启动期注入）</summary>
    public static Action<Models.DataTemplate>? ShowMarketTemplateDialog { get; set; }

    /// <summary>将市场模板落地为侧边栏数据卡片回调（由启动期注入）</summary>
    public static Action<Models.DataTemplate>? AddDataTemplateFromMarket { get; set; }
    /// <summary>分发自定义协议请求，返回 (HTTP 状态码, JSON 响应体)</summary>
    public static (int Status, string Json) HandleScheme(string uriString)
    {
        try
        {
            var uri = new Uri(uriString);
            switch (uri.AbsolutePath.TrimEnd('/'))
            {
                case "/data-templates/list":
                    return (200, GetTemplates());

                case "/data-templates/added":
                    return (200, GetAddedMarketIds());

                case "/data-templates/open":
                    return OpenTemplateDialog(uri.Query);

                case "/data-templates/add":
                    return AddTemplate(uri.Query);

                default:
                    return (404, "{\"ok\":false,\"message\":\"unknown path\"}");
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataTemplateMarket] scheme handling error: {ex.Message}");
            return (500, $"{{\"ok\":false,\"message\":{JsonConvert.SerializeObject(ex.Message)}}}");
        }
    }

    /// <summary>返回 data-templates/ 目录下全部模板（内置 + 用户自建）</summary>
    private static string GetTemplates()
    {
        var templates = Models.DataTemplateManager.Load().Templates;
        return JsonConvert.SerializeObject(templates);
    }

    /// <summary>
    /// 返回本机已添加的市场模板 ID 列表（Source=market；Id 为 tid 密文，
    /// 旧版 /add 链路重复添加可能带 -时间戳 后缀，由市场页前缀匹配兼容）。
    /// 市场页据此在卡片上展示「已添加」标记（对齐插件市场已安装检测）。
    /// </summary>
    private static string GetAddedMarketIds()
    {
        var ids = Models.DataTemplateManager.Load().Templates
            .Where(t => t.IsMarketSourced
                        && !string.IsNullOrEmpty(t.Id))
            .Select(t => t.Id)
            .Distinct()
            .ToList();
        return JsonConvert.SerializeObject(new { ok = true, ids });
    }

    /// <summary>
    /// 市场页点「添加」：按加密行 ID 后台拉取模板详情，成功后切 UI 线程唤起
    /// 原生数据项配置对话框（含变量名/团队/浏览器与占位符参数）。fire-and-forget，立即返回 ok。
    /// </summary>
    private static (int Status, string Json) OpenTemplateDialog(string query)
    {
        var tid = ParseQuery(query).GetValueOrDefault("tid") ?? "";
        if (string.IsNullOrEmpty(tid))
            return (400, "{\"ok\":false,\"message\":\"missing tid\"}");

        _ = Task.Run(async () =>
        {
            var tpl = await Composition.AppContainer.Resolve<TeamService>().GetMarketTemplateAsync(tid);
            if (tpl == null)
            {
                Framework.RuntimeLog.Debug("[DataTemplateMarket] failed to fetch template details or it has been removed");
                return;
            }
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (ShowMarketTemplateDialog != null) ShowMarketTemplateDialog(tpl);
                    else Framework.RuntimeLog.Warn("[DataTemplateMarket] ShowMarketTemplateDialog not injected; dropped");
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[DataTemplateMarket] failed to open config dialog: {ex.Message}");
                }
            }));
        });
        return (200, "{\"ok\":true}");
    }

    /// <summary>
    /// 添加市场页配置好的模板（TargetUrl 占位符已由页面替换为实际值）：
    /// 存入 user-templates.json（Id 冲突自动追加时间戳，避免覆盖同名历史实例），
    /// 再切 UI 线程在当前侧边栏新建数据看板卡片并同步轮询服务。
    /// </summary>
    private static (int Status, string Json) AddTemplate(string query)
    {
        var config = ParseQuery(query).GetValueOrDefault("config") ?? "";
        if (string.IsNullOrEmpty(config))
            return (400, "{\"ok\":false,\"message\":\"missing config\"}");

        var tpl = JsonConvert.DeserializeObject<Models.DataTemplate>(config);
        if (tpl == null || string.IsNullOrEmpty(tpl.Name)
            || string.IsNullOrEmpty(tpl.TargetUrl) || string.IsNullOrEmpty(tpl.Selector))
            return (400, "{\"ok\":false,\"message\":\"invalid template config\"}");
        if (tpl.RefreshIntervalSeconds <= 0) tpl.RefreshIntervalSeconds = 60;

        var manager = Models.DataTemplateManager.Load();
        if (string.IsNullOrEmpty(tpl.Id))
            tpl.Id = "market-" + Guid.NewGuid().ToString("N")[..8];
        // 来源标记：市场下载落地（设置页「我的数据模板」据此显示来源标签，且不允许再上传回市场）
        tpl.Source = "market";
        tpl.MarketPublished = false;
        // 同一市场模板可用不同参数反复添加；Id 冲突会覆盖旧实例，追加时间戳区分
        if (manager.Templates.Any(t => t.Id == tpl.Id))
            tpl.Id = $"{tpl.Id}-{DateTimeOffset.Now.ToUnixTimeMilliseconds()}";
        manager.SaveUserTemplate(tpl);

        // 落地 UI：当前活跃的侧边栏面板新增数据卡片
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (AddDataTemplateFromMarket != null) AddDataTemplateFromMarket(tpl);
                else Framework.RuntimeLog.Warn("[DataTemplateMarket] AddDataTemplateFromMarket not injected; dropped");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[DataTemplateMarket] failed to add module: {ex.Message}");
            }
        }));
        return (200, "{\"ok\":true}");
    }

    /// <summary>解析 query 字符串为字典（自动 URL 解码）</summary>
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            var key = Uri.UnescapeDataString(pair[..idx]);
            var value = Uri.UnescapeDataString(pair[(idx + 1)..]);
            dict[key] = value;
        }
        return dict;
    }
}
