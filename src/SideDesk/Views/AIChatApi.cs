using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk
{
    /// <summary>AIChatDialog 的 **API 调用职责**：主类超冻结基线（类聚合棘轮），partial 不减总量，故独立成类。
    /// 无实例状态——HttpClient 与消息列表由调用方传入。</summary>
    internal static class AIChatApi
    {
    internal static async Task<string> CallWithToolsAsync(HttpClient http, List<Dictionary<string, string>> messages, AIConfig config, Action<string>? status = null)
    {
        const int MaxToolRounds = 8;
        var modelInfo = Composition.AppContainer.Resolve<AIConfigService>().GetSelectedModel();
        string apiBase = modelInfo.ApiBaseUrl;
        string apiKey = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(modelInfo.Id);
        string modelId = config.CustomModelId;
        if (string.IsNullOrEmpty(modelId))
            modelId = modelInfo.DefaultModelId;

        string url = AIConfigService.BuildChatCompletionsUrl(apiBase);
        // 注册表生效时（已登录）用服务端清单，否则内置工具（隐私模式）
        var tools = McpToolRegistryService.GetActiveToolDefinitions();

        Framework.RuntimeLog.Debug($"[AIChat] request: POST {url}");
        Framework.RuntimeLog.Debug($"[AIChat] model: {modelId}, ApiKey: {(string.IsNullOrEmpty(apiKey) ? "(empty)" : apiKey.Substring(0, Math.Min(6, apiKey.Length)) + "***")}");

        // 构建带 system prompt 的消息列表
        var apiMessages = new List<Dictionary<string, object>>();
        apiMessages.Add(new Dictionary<string, object>
        {
            { "role", "system" },
            { "content", "你是微屏(SideDesk)的内置AI助手。你可以通过工具调用来操作微屏应用，包括查看状态、切换主题、管理便签等。当用户请求操作应用时，请主动调用对应工具。删除便签时必须先向用户展示便签内容并获得确认，确认后才用 confirm=\"true\" 执行删除。回复请用中文。" }
        });
        foreach (var msg in messages)
            apiMessages.Add(new Dictionary<string, object> { { "role", msg["role"] }, { "content", msg["content"] } });

        for (int round = 0; round < MaxToolRounds; round++)
        {
            var requestBody = new Dictionary<string, object>
            {
                { "model", modelId },
                { "messages", apiMessages },
                { "temperature", 0.7 },
                { "max_tokens", 2048 },
                { "tools", tools }
            };

            string json = JsonConvert.SerializeObject(requestBody);
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Add("Authorization", "Bearer " + apiKey);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            HttpResponseMessage response = await http.SendAsync(request);
            string responseJson = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                Framework.RuntimeLog.Debug($"[AIChat] request failed: {(int)response.StatusCode} {response.StatusCode}");
                Framework.RuntimeLog.Debug($"[AIChat] response body: {responseJson}");
                throw new Exception($"{(int)response.StatusCode} {response.StatusCode} - {(responseJson.Length > 200 ? responseJson[..200] + "…" : responseJson)}");
            }

            Framework.RuntimeLog.Debug($"[AIChat] response ok, length: {responseJson.Length}");
            var responseObj = JObject.Parse(responseJson);
            var choice = responseObj["choices"]?[0];
            var message = choice?["message"];

            if (message == null)
                return Framework.Lang.T("aiChat.noResponseContent");

            var toolCalls = message["tool_calls"] as JArray;

            // 无工具调用 → 返回最终文本
            if (toolCalls == null || toolCalls.Count == 0)
            {
                return message["content"]?.ToString() ?? "";
            }

            // 有工具调用：把 assistant 消息（含 tool_calls）加入上下文
            apiMessages.Add(new Dictionary<string, object>
            {
                { "role", "assistant" },
                { "content", message["content"]?.ToString() ?? "" },
                { "tool_calls", toolCalls }
            });

            // 逐个执行工具
            foreach (var tc in toolCalls)
            {
                var toolCallId = tc["id"]?.ToString() ?? "";
                var funcName = tc["function"]?["name"]?.ToString() ?? "";
                var funcArgs = tc["function"]?["arguments"]?.ToString() ?? "{}";

                // UI 反馈
                status?.Invoke(Framework.Lang.TF("aiChat.callingTool", funcName));
                Framework.RuntimeLog.Debug($"[AIChat] tool call: {funcName}({funcArgs})");

                // 执行工具
                string toolResult = AIToolService.ExecuteTool(funcName, funcArgs);

                // 把工具结果加入上下文
                apiMessages.Add(new Dictionary<string, object>
                {
                    { "role", "tool" },
                    { "tool_call_id", toolCallId },
                    { "content", toolResult }
                });
            }

            status?.Invoke(Framework.Lang.T("aiChat.thinking"));
        }

        return Framework.Lang.T("aiChat.toolCallRoundsExceeded");
    }
    internal static object GetModelDisplayContent(Models.AIModelInfo model)
        => Controls.ModelDisplay.CreateDisplayContent(model);
}
    }
