using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// <see cref="HttpServerService"/> 的**测试端点**（partial 拆分——主文件冻结只减不增，新测试端点在此生长）：
/// test-mode 专用的 E2E 驱动面（#150 尾巴）。生产（非 test-mode）一律 404。
/// </summary>
public sealed partial class HttpServerService
{
    /// <summary>/test/* 总分发（#514 起多路由：lang / dsh）。生产（非 test-mode）一律 404。</summary>
    private static async Task HandleTestRouteAsync(HttpListenerContext context, string method, string path)
    {
        switch (path)
        {
            case "/test/lang":
                await HandleTestLangAsync(context, method);
                return;
            case "/test/dsh/sidecar":
            case "/test/dsh/ai-button":
            case "/test/dsh/lastoutcome":
                await HandleTestDshAsync(context, method, path);
                return;
            default:
                WriteJson(context.Response, 404, new JObject { ["error"] = $"unknown test endpoint: {path}" }.ToString());
                return;
        }
    }

    /// <summary>
    /// DSH AI 按钮接管链路 E2E 驱动面（#514 场景 C——此前 SidecarState 未就绪分支只有单测、
    /// E2E 无法构造）：真实应用进程里武装边车故障 / 触发接管 / 读回落点状态与提示计数。
    /// </summary>
    private static async Task HandleTestDshAsync(HttpListenerContext context, string method, string path)
    {
        var resp = context.Response;
        if (!Framework.RuntimeMode.IsTestMode)
        {
            WriteJson(resp, 404, new JObject { ["error"] = "test endpoints only in test-mode" }.ToString());
            return;
        }

        // GET /test/dsh/lastoutcome → { state, prompts }
        if (method == "GET" && path == "/test/dsh/lastoutcome")
        {
            WriteJson(resp, 200, new JObject
            {
                ["state"] = Modules.DshAiChatLauncher.LastStateForTest,
                ["prompts"] = Modules.DshAiChatLauncher.PromptCountForTest,
            }.ToString());
            return;
        }

        // POST /test/dsh/sidecar {"ready": false|true} → 武装/解除边车故障（产物路径指到不存在路径 → EnsureStartedAsync 快速失败）
        if (method == "POST" && path == "/test/dsh/sidecar")
        {
            bool ready = true;
            using (var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding ?? Encoding.UTF8))
            {
                try { ready = JObject.Parse(reader.ReadToEnd()).Value<bool?>("ready") ?? true; }
                catch { /* 缺省 ready=true */ }
            }
            Modules.DshModuleService.ExePathProvider = ready
                ? () => Modules.DshModuleService.ExePath
                : () => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sidedesk-test", "no-such-DshSidecar.exe");
            Modules.DshAiChatLauncher.ResetForTest();
            WriteJson(resp, 200, new JObject { ["ready"] = ready }.ToString());
            return;
        }

        // POST /test/dsh/ai-button {"mode":"dsh"} → 直接触发接管并等飞行任务落地（等价按钮点击的后端路径）
        if (method == "POST" && path == "/test/dsh/ai-button")
        {
            string mode = "dsh";
            using (var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding ?? Encoding.UTF8))
            {
                try { mode = JObject.Parse(reader.ReadToEnd()).Value<string>("mode") ?? mode; }
                catch { }
            }
            if (!Modules.DshAiChatLauncher.TryTakeOver(mode))
            {
                WriteJson(resp, 400, new JObject { ["error"] = $"mode not taken over: {mode}" }.ToString());
                return;
            }
            await (Modules.DshAiChatLauncher.LastFlightForTest ?? Task.CompletedTask);
            WriteJson(resp, 200, new JObject
            {
                ["state"] = Modules.DshAiChatLauncher.LastStateForTest,
                ["prompts"] = Modules.DshAiChatLauncher.PromptCountForTest,
            }.ToString());
            return;
        }

        WriteJson(resp, 405, new JObject { ["error"] = "method not allowed" }.ToString());
    }

    /// <summary>语言切换 E2E：真实应用进程里驱动 Lang.Apply（#157 刷新链路的入口）。</summary>
    private static async Task HandleTestLangAsync(HttpListenerContext context, string method)
    {
        var resp = context.Response;

        // 生产不暴露（RuntimeMode 守卫，非 test-mode 一律 404）
        if (!Framework.RuntimeMode.IsTestMode)
        {
            WriteJson(resp, 404, new JObject { ["error"] = "test endpoints only in test-mode" }.ToString());
            return;
        }

        if (method == "GET")
        {
            WriteJson(resp, 200, new JObject
            {
                ["current"] = Framework.Lang.Current,
                ["sample"] = Framework.Lang.T("common.start"),
            }.ToString());
            return;
        }

        if (method == "POST")
        {
            string body;
            using (var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding ?? Encoding.UTF8))
                body = reader.ReadToEnd();
            var lang = "zh-CN";
            try
            {
                var json = JObject.Parse(body);
                lang = json.Value<string>("lang") ?? lang;
            }
            catch { /* 非 JSON → 缺省 zh-CN */ }

            // 不支持的语言 → 400（Resolve 会静默回落系统语言——端点必须显形，#150 尾巴）
            if (!Framework.Lang.SupportedLanguages.Contains(lang))
            {
                WriteJson(resp, 400, new JObject
                {
                    ["error"] = $"unsupported language: {lang}",
                    ["supported"] = new JArray(Framework.Lang.SupportedLanguages),
                }.ToString());
                return;
            }

            Framework.Lang.Apply(lang);
            WriteJson(resp, 200, new JObject
            {
                ["current"] = Framework.Lang.Current,
                ["sample"] = Framework.Lang.T("common.start"),
            }.ToString());
            return;
        }

        WriteJson(resp, 405, new JObject { ["error"] = "method not allowed" }.ToString());
    }

    /// <summary>POST /notify → 通知栏推送（走真实渲染链路；实现在 partial，主文件冻结只减不增）。</summary>
    private static void HandleNotifyAsync(HttpListenerContext context)
    {
        var req = context.Request;
        var resp = context.Response;

        string body;
        using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
            body = reader.ReadToEnd();

        string title = "SideDesk";
        string? text = null;
        try
        {
            var json = JObject.Parse(body);
            title = json.Value<string>("title") ?? title;
            text = json.Value<string>("body") ?? json.Value<string>("text");
        }
        catch { text = body; } // 非 JSON 时整体作为正文

        var payload = new NotificationPayload
        {
            Title = title,
            Body = text,
            Timeout = 5
        };

        // 通知渲染需在 UI 线程执行
        System.Windows.Application.Current?.Dispatcher.Invoke(
            () => Composition.AppContainer.Resolve<NotificationService>().Enqueue(payload));

        WriteJson(resp, 200, new JObject { ["ok"] = true }.ToString());
    }
}
