using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services.Plugins;

/// <summary>
/// HTML 插件的 AI 代理桥（issue #187）：宿主用已配置的对话模型（AIConfigService，与 AI 对话
/// 同一服务商与密钥）替插件执行 chat completions，密钥绝不下发插件页面。
///
/// <para><b>为什么必须由宿主代理</b>：WebView2 沙箱 CSP connect-src 'self' 阻断插件直连外部 API，
/// 且 html-plugin-spec §6.4 安全红线要求桥不透传任何凭据——插件声明 permissions:["ai"] 后，
/// 只能把消息列表交给宿主，由宿主发出请求并只回传正文。</para>
///
/// <para>纯逻辑（权限判定 / 参数校验 / 请求体构造 / 响应解析）与 IO（HTTP）分离开，
/// 前者供 SideDesk.Tests 不经 WebView2 直接单测。</para>
/// </summary>
internal static class HtmlPluginAiBridge
{
    /// <summary>aiChat 方法对应的 manifest 权限名（plugin.json 的 permissions 数组元素）</summary>
    internal const string RequiredPermission = "ai";

    /// <summary>消息条数上限（防插件拼出超长上下文拖垮请求）</summary>
    private const int MaxMessages = 64;

    /// <summary>单条消息字符上限</summary>
    private const int MaxMessageChars = 32_000;

    private const double MinTemperature = 0.0;
    private const double MaxTemperature = 2.0;
    private const int MinMaxTokens = 16;
    private const int MaxMaxTokens = 8_192;

    /// <summary>叙事生成的温度/长度缺省——比"整理文字"类任务高，模型需要创造力</summary>
    private const double DefaultTemperature = 0.8;
    private const int DefaultMaxTokens = 2_048;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

    /// <summary>解析后的 aiChat 请求参数</summary>
    internal sealed record AiChatRequest(JArray Messages, double Temperature, int MaxTokens);

    /// <summary>权限判定：plugin.json 声明了 permissions:["ai"] 才放行（默认拒绝）</summary>
    internal static bool HasPermission(PluginConfig? config) =>
        config?.Permissions?.Any(p => RequiredPermission.Equals(p, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>
    /// 参数校验。合法返回 null 并带出请求对象；否则返回错误说明（桥回 invalidParams）。
    /// temperature / maxTokens 缺省时取叙事生成缺省值。
    /// </summary>
    internal static string? TryParseParams(JToken? parameters, out AiChatRequest? request)
    {
        request = null;
        if (parameters is not JObject obj)
            return "参数必须是 JSON 对象 { messages, temperature?, maxTokens? }";

        if (obj["messages"] is not JArray messages || messages.Count == 0)
            return "messages 必须是非空数组";
        if (messages.Count > MaxMessages)
            return $"messages 条数超过上限（{MaxMessages}）";
        foreach (var m in messages)
        {
            if (m is not JObject entry || string.IsNullOrWhiteSpace(entry["role"]?.ToString()) || entry["content"] == null)
                return "messages 元素必须是 { role, content }";
            if ((entry["content"]?.ToString()?.Length ?? 0) > MaxMessageChars)
                return $"单条消息超过长度上限（{MaxMessageChars} 字符）";
        }

        var temperature = DefaultTemperature;
        var tempToken = obj["temperature"];
        if (tempToken != null && tempToken.Type != JTokenType.Null)
        {
            // 严格判型：Newtonsoft 的 Value<double?> 遇到非数字字符串会抛 FormatException，
            // 而校验层必须对任意 JSON 类型返回结构化错误而不是抛异常
            double? t = tempToken.Type is JTokenType.Integer or JTokenType.Float
                ? Convert.ToDouble(tempToken, System.Globalization.CultureInfo.InvariantCulture)
                : null;
            if (t is null || t < MinTemperature || t > MaxTemperature)
                return $"temperature 必须是 {MinTemperature}~{MaxTemperature} 之间的数字";
            temperature = t.Value;
        }

        var maxTokens = DefaultMaxTokens;
        var tokensToken = obj["maxTokens"];
        if (tokensToken != null && tokensToken.Type != JTokenType.Null)
        {
            int? n = tokensToken.Type == JTokenType.Integer ? tokensToken.Value<int>() : null;
            if (n is null || n < MinMaxTokens || n > MaxMaxTokens)
                return $"maxTokens 必须是 {MinMaxTokens}~{MaxMaxTokens} 之间的整数";
            maxTokens = n.Value;
        }

        request = new AiChatRequest(messages, temperature, maxTokens);
        return null;
    }

    /// <summary>构造 OpenAI 兼容 chat/completions 请求体（与 AIChatApi.CallWithToolsAsync 同形状）</summary>
    internal static string BuildRequestBody(AiChatRequest request, string modelId)
    {
        var body = new JObject
        {
            ["model"] = modelId,
            ["messages"] = request.Messages.DeepClone(),
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens,
        };
        return body.ToString(Formatting.None);
    }

    /// <summary>从成功响应中提取正文；形状不符返回 null</summary>
    internal static string? ExtractContent(string responseJson)
    {
        try
        {
            return JObject.Parse(responseJson)["choices"]?[0]?["message"]?["content"]?.ToString();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 构造 aiInfo 响应体（纯函数，issue #188 供单测）：只暴露模型身份元数据——
    /// providerId / providerName / modelId / region / hasKey，供插件做"形象随模型切换"。
    /// 红线：绝不含 ApiBaseUrl 与任何密钥材料（base url 可能指向内网中转地址，同样不可下发）。
    /// </summary>
    internal static JObject BuildInfo(Models.AIModelInfo model, bool hasKey, string? customModelId)
    {
        var modelId = string.IsNullOrEmpty(customModelId) ? model.DefaultModelId : customModelId;
        return new JObject
        {
            ["providerId"] = model.Id,
            ["providerName"] = model.Name,
            ["modelId"] = modelId ?? string.Empty,
            ["region"] = model.Region,
            ["hasKey"] = hasKey,
        };
    }

    /// <summary>
    /// 执行 AI 调用。**永不抛异常**：任何失败（宿主未配置模型/密钥、网络错、HTTP 错、响应形状不符）
    /// 都以 (null, 错误说明) 返回，由桥转成结构化错误回给插件——AI 不可用不该击穿插件页面。
    /// </summary>
    internal static async Task<(string? Content, string? Error)> ChatAsync(
        AiChatRequest request, CancellationToken cancellationToken = default)
    {
        string url, apiKey, modelId;
        try
        {
            var model = Composition.AppContainer.Resolve<AIConfigService>().GetSelectedModel();
            var cfg = Composition.AppContainer.Resolve<AIConfigService>().GetConfig();
            apiKey = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(model.Id);
            if (string.IsNullOrWhiteSpace(model.ApiBaseUrl) || string.IsNullOrWhiteSpace(apiKey))
                return (null, "宿主未配置 AI 模型或 API 密钥（SideDesk 设置 → 大模型）");
            modelId = string.IsNullOrEmpty(cfg.CustomModelId) ? model.DefaultModelId : cfg.CustomModelId;
            url = AIConfigService.BuildChatCompletionsUrl(model.ApiBaseUrl);
        }
        catch (Exception ex)
        {
            return (null, "读取宿主 AI 配置失败：" + ex.Message);
        }

        try
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(BuildRequestBody(request, modelId), Encoding.UTF8, "application/json"),
            };
            httpRequest.Headers.Add("Authorization", "Bearer " + apiKey);

            using var response = await Http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Framework.RuntimeLog.Warn("PluginLoader",
                    $"[HtmlPluginAiBridge] chat completions 失败：HTTP {(int)response.StatusCode}");
                return (null, $"上游返回 HTTP {(int)response.StatusCode}");
            }

            var content = ExtractContent(body);
            return content == null ? (null, "响应缺少 choices[0].message.content") : (content, null);
        }
        catch (OperationCanceledException)
        {
            return (null, "请求已取消或超时");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("PluginLoader", $"[HtmlPluginAiBridge] chat completions 异常：{ex.Message}");
            return (null, "请求失败：" + ex.Message);
        }
    }
}
