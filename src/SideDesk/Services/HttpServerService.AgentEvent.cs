using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// AGENT 会话 hook 接收端点（#877）：各 AI 编程平台的 Hook 把事件 JSON POST 到这里，
/// 转 <see cref="AgentWatchService.ApplyHookEvent"/> 写入实时状态覆盖。实现在 partial（主文件冻结）。
/// </summary>
public sealed partial class HttpServerService
{
    /// <summary>POST /agent-event?platform=&lt;id&gt; → 接收 hook 事件（session_id / hook_event_name 在 body）。</summary>
    private static void HandleAgentEvent(LoopbackHttpContext context)
    {
        var req = context.Request;
        var resp = context.Response;

        string platform = "";
        var query = req.Url?.Query ?? "";
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv[0] == "platform" && kv.Length == 2) platform = Uri.UnescapeDataString(kv[1]);
        }

        string body;
        using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
            body = reader.ReadToEnd();

        // 打出事件原文便于排查 hook 推送（body 是会话/事件遥测，不含 settings.json 密钥）
        Framework.RuntimeLog.Debug($"[HttpServer] /agent-event platform={platform} body={body}");

        try
        {
            var json = JObject.Parse(body);
            string sessionId = json.Value<string>("session_id") ?? "";
            string eventName = json.Value<string>("hook_event_name") ?? "";
            Composition.AppContainer.Resolve<AgentWatchService>().ApplyHookEvent(platform, sessionId, eventName);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"hook 事件解析失败：{ex.Message}");
        }

        // 回空 JSON 对象：http 型 hook 把响应当 hook 输出解析，空对象=不干预；async 型忽略响应
        WriteJson(resp, 200, new JObject { ["ok"] = true }.ToString());
    }
}