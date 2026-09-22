using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 模型选择器的展示名（#81 迭代）：小 logo + 简写（如 深度求索(DeepSeek) → 🐋 DS 4.1 Flash），
/// 取代服务商长名。品牌简写/emoji 属数据值，不接入翻译；自定义模型用 🔗 + 用户自取名。
/// </summary>
internal static class ModelDisplay
{
    /// <summary>provider id → (logo, 简写)；deepseek 再按模型 ID 细分版本。</summary>
    private static readonly System.Collections.Generic.Dictionary<string, (string Logo, string Short)> Map = new()
    {
        ["deepseek"] = ("🐋", "DS"),
        ["openai"] = ("🤖", "OpenAI"),
        ["anthropic"] = ("✳️", "Claude"),
        ["google"] = ("✨", "Gemini"),
        ["qwen"] = ("🌀", "Qwen"),
        ["glm"] = ("🧠", "GLM"),
        ["kimi"] = ("🌙", "Kimi"),
        ["doubao"] = ("🫘", "豆包"),
        ["wenxin"] = ("🌸", "文心"),
        ["hunyuan"] = ("🌊", "混元"),
        ["spark"] = ("⚡", "星火"),
        ["minimax"] = ("🐚", "MiniMax"),
        ["mimo"] = ("📱", "Mimo"),
        ["tencentcloud"] = ("☁️", "腾讯云"),
        ["groq"] = ("🚀", "Groq"),
        ["xai"] = ("🛰️", "Grok"),
        ["mistral"] = ("🌬️", "Mistral"),
        ["perplexity"] = ("🔎", "PPLX"),
        ["together"] = ("🧩", "Together"),
        ["cohere"] = ("🔗", "Cohere"),
    };

    /// <summary>deepseek 模型 ID → 版本简写（V4.1 Flash 为 2026-09 现行规范 ID）。
    /// 大小写规整：Flash 用首字母大写（全大写 FLASH 在小面板里更宽且更吵，2026-09-21 用户定稿）。</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> DeepseekModelShort = new()
    {
        ["deepseek-flash"] = "DS 4.1 Flash",
        ["deepseek-v4-pro"] = "DS V4 Pro",
    };

    /// <summary>小 logo（未知 provider/自定义模型 → 🔗）。</summary>
    internal static string Logo(AIModelInfo model) =>
        Map.TryGetValue(model.Id, out var v) ? v.Logo : "🔗";

    /// <summary>简写：自定义模型用用户起的名；deepseek 按模型 ID 带版本；未知 provider → 模型 ID。</summary>
    internal static string Short(AIModelInfo model)
    {
        if (model.Region == "custom") return model.Name; // 用户自取名优先
        if (model.Id == "deepseek" &&
            DeepseekModelShort.TryGetValue(model.DefaultModelId ?? "", out var ds))
            return ds;
        if (Map.TryGetValue(model.Id, out var v)) return v.Short;
        return string.IsNullOrWhiteSpace(model.DefaultModelId) ? model.Name : model.DefaultModelId;
    }

    /// <summary>选择器行 / 当前模型行的完整展示："🐋 DS 4.1 Flash"。
    /// 侧栏面板最窄约 97px：展示串要能整行放下（2026-09-21 实机截图确认 "DS 4.1 FLASH" 被面板右缘截断成 "DS 4.1 FLA"）。</summary>
    internal static string Display(AIModelInfo model) => $"{Logo(model)} {Short(model)}";
}
