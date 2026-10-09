using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services.Modules;

/// <summary>
/// DSH AI 按钮接管链路的 /test/dsh/* E2E 驱动面（#514 场景 C——SidecarState 未就绪分支此前只有单测、E2E 无法构造）。
/// 放 Modules 域并经 <see cref="HttpServerService.ExtraTestRoutes"/> 自注册（ModuleInitializer）：
/// HttpServerService 领域扇出冻结（只减不增），宿主测试端点分片不得直引本域类型（#525 gates 教训）。
/// </summary>
internal static class DshTestEndpoints
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Register()
    {
        HttpServerService.ExtraTestRoutes["/test/dsh/sidecar"] = (ctx, method) => HandleAsync(ctx, method, "/test/dsh/sidecar");
        HttpServerService.ExtraTestRoutes["/test/dsh/ai-button"] = (ctx, method) => HandleAsync(ctx, method, "/test/dsh/ai-button");
        HttpServerService.ExtraTestRoutes["/test/dsh/lastoutcome"] = (ctx, method) => HandleAsync(ctx, method, "/test/dsh/lastoutcome");
    }

    private static async Task HandleAsync(HttpListenerContext context, string method, string path)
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
                ["state"] = DshAiChatLauncher.LastStateForTest,
                ["prompts"] = DshAiChatLauncher.PromptCountForTest,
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
                catch { } // 静默: 非 JSON/缺键按缺省值处理（E2E 驱动面，无诊断价值）
            }
            DshModuleService.ExePathProvider = ready
                ? () => DshModuleService.ExePath
                : () => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sidedesk-test", "no-such-DshSidecar.exe");
            DshAiChatLauncher.ResetForTest();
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
                catch { } // 静默: 非 JSON/缺键按缺省 dsh 处理（E2E 驱动面）
            }
            if (!DshAiChatLauncher.TryTakeOver(mode))
            {
                WriteJson(resp, 400, new JObject { ["error"] = $"mode not taken over: {mode}" }.ToString());
                return;
            }
            await (DshAiChatLauncher.LastFlightForTest ?? Task.CompletedTask);
            WriteJson(resp, 200, new JObject
            {
                ["state"] = DshAiChatLauncher.LastStateForTest,
                ["prompts"] = DshAiChatLauncher.PromptCountForTest,
            }.ToString());
            return;
        }

        WriteJson(resp, 405, new JObject { ["error"] = "method not allowed" }.ToString());
    }

    private static void WriteJson(HttpListenerResponse resp, int statusCode, string json)
    {
        var buffer = Encoding.UTF8.GetBytes(json);
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = buffer.Length;
        resp.OutputStream.Write(buffer, 0, buffer.Length);
        resp.Close();
    }
}
