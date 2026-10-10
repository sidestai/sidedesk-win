using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services.Voice;

/// <summary>
/// 整理文字的 LLM 增强层（ADR-0014）：把 ASR 原文交给已选中的对话模型按
/// <c>resources/prompts/voice-polish.md</c> 的规则去水词。
///
/// <para><b>它是增强，不是依赖</b>：规则层 <see cref="SpeechTextPolisher"/> 永远可用、永远不联网；
/// 本类在**任何**失败路径（未配置密钥、网络错、超时、返回不合法、被取消）都返回 <c>null</c>，
/// 调用方随即回落到规则层结果。整理文字绝不能因为"AI 不可用"而变成不可用。</para>
///
/// <para><b>为什么要做结果合法性检查</b>：语言模型最常见的两种坏输出是——把提示词自己复述回来、
/// 或者顺手把用户的话改写/扩写了。这两种都会让用户看到"它改我说话"，比不整理糟得多。
/// 所以除了长度守卫，还要挡住明显的提示词回声。</para>
///
/// <para><b>复用对话模型配置</b>：模型与密钥取自 <see cref="AIConfigService"/>，与 AI 对话同一个服务商，
/// 不新增配置项、不新增密钥入口。请求形状与 <c>AIChatApi.CallWithToolsAsync</c> 保持一致。</para>
/// </summary>
public sealed class VoicePolishLlmClient
{
    /// <summary>提示词文件缺失时的内置兜底（与 resources/prompts/voice-polish.md 同义）</summary>
    private const string FallbackPrompt =
        "把用户给你的语音转写文本整理成通顺的书面文字：去掉口头语与填充词、去掉结巴重复、补上标点。" +
        "只做整理不做改写——不得增删事实、不得替换用词、不得调整顺序。只输出正文，不要解释。";

    /// <summary>整理结果相对原文的最大放大倍数（超出即判定为模型扩写，丢弃）</summary>
    private const double MaxGrowthFactor = 3.0;

    /// <summary>结果里出现这些片段即判定为提示词回声/解释性输出，丢弃</summary>
    private static readonly string[] EchoMarkers =
    {
        "规则：", "整理后", "以下是", "原始文本", "输出：", "```",
    };

    private static readonly HttpClient Http = new();

    /// <summary>
    /// 当前是否具备调用条件（选中了模型、有 BaseUrl、配了密钥）。
    /// 调用方据此决定是否显示「AI 整理」入口——未配置时静默降级为规则层。
    /// </summary>
    public static bool IsConfigured()
    {
        try
        {
            var model = Composition.AppContainer.Resolve<AIConfigService>().GetSelectedModel();
            if (string.IsNullOrWhiteSpace(model.ApiBaseUrl)) return false;
            return !string.IsNullOrWhiteSpace(Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(model.Id));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 整理文本。成功返回整理后的文本；**任何失败返回 null**（调用方回落到规则层结果）。
    /// </summary>
    public async Task<string?> PolishAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!IsConfigured()) return null;

        int timeoutMs = Framework.Tuning.Int("voice", "polish.timeoutMs", 8000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Math.Max(1000, timeoutMs));

        try
        {
            var model = Composition.AppContainer.Resolve<AIConfigService>().GetSelectedModel();
            var cfg = Composition.AppContainer.Resolve<AIConfigService>().GetConfig();
            var apiKey = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(model.Id);
            var modelId = string.IsNullOrEmpty(cfg.CustomModelId) ? model.DefaultModelId : cfg.CustomModelId;
            var url = AIConfigService.BuildChatCompletionsUrl(model.ApiBaseUrl);

            var systemPrompt = Framework.Tuning.Prompt("voice-polish", FallbackPrompt);
            var body = new
            {
                model = modelId,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = text },
                },
                temperature = 0.2,      // 整理任务要的是稳定复现，不是创造力
                max_tokens = 1024,
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("Authorization", "Bearer " + apiKey);

            using var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Framework.RuntimeLog.Warn("Voice", $"整理文字 LLM 失败：HTTP {(int)response.StatusCode}，回落规则层");
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var content = JObject.Parse(json)["choices"]?[0]?["message"]?["content"]?.ToString();
            return Sanitize(content, text);
        }
        catch (OperationCanceledException)
        {
            Framework.RuntimeLog.Warn("Voice", $"整理文字 LLM 超时（{timeoutMs}ms），回落规则层");
            return null;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Voice", $"整理文字 LLM 异常，回落规则层：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 结果合法性检查：去掉模型爱加的包裹引号后，长度与内容都过关才返回；否则 null。
    /// 每一道守卫都对应一种"用户会觉得它改我说话"的坏输出。
    /// </summary>
    private static string? Sanitize(string? content, string input)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        var text = content.Trim();

        // 模型常把整段用引号或代码块包起来——剥掉包裹，不是丢弃
        if (text.Length >= 2 && text[0] == '“' && text[^1] == '”') text = text[1..^1].Trim();
        else if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') text = text[1..^1].Trim();

        if (text.Length == 0) return null;

        // 守卫①：明显变长 → 模型在扩写/解释
        if (text.Length > input.Length * MaxGrowthFactor + 40) return null;

        // 守卫②：复述了提示词或加了说明 → 不是正文
        foreach (var marker in EchoMarkers)
        {
            if (text.Contains(marker, StringComparison.Ordinal)) return null;
        }

        // 守卫③：多行且带列表符号 → 模型把整理做成了"分析"
        if (text.Contains('\n') && (text.Contains("- ") || text.Contains("1. "))) return null;

        return text;
    }
}
