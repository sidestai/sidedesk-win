using SideDesk.Models;

namespace SideDesk.Controls;

/// <summary>
/// 模型选择器的展示名（#81 迭代；2026-09-30 起图标走 <see cref="BrandIcons"/> 矢量——
/// 红线：图标禁 emoji）：小图标 + 简写（如 深度求索(DeepSeek) → [icon] DS 4.1 Flash），
/// 取代服务商长名。品牌简写属数据值，不接入翻译；自定义模型用用户自取名。
/// 图标与文本**分开取**（<see cref="Icon"/> + <see cref="Short"/>），由消费方自行布局——
/// 纯字符串拼图标是 emoji 时代的形态，已废。
/// </summary>
internal static class ModelDisplay
{
    /// <summary>deepseek 模型 ID → 版本简写（V4.1 Flash 为 2026-09 现行规范 ID）。
    /// 大小写规整：Flash 用首字母大写（全大写 FLASH 在小面板里更宽且更吵，2026-09-21 用户定稿）。</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> DeepseekModelShort = new()
    {
        ["deepseek-flash"] = "DS 4.1 Flash",
        ["deepseek-v4-pro"] = "DS V4 Pro",
    };

    /// <summary>glm 模型 ID → 版本简写（KTH 网关 2026-09-30 接入）。</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> GlmModelShort = new()
    {
        ["glm-5.3-flash"] = "GLM 5.3 Flash",
    };

    /// <summary>简写：自定义模型用用户起的名；deepseek/glm 按模型 ID 带版本；其余用服务商短名。</summary>
    internal static string Short(AIModelInfo model)
    {
        if (model.Region == "custom") return model.Name; // 用户自取名优先
        var byId = model.Id switch
        {
            "deepseek" => DeepseekModelShort.TryGetValue(model.DefaultModelId ?? "", out var ds) ? ds : null,
            "glm" => GlmModelShort.TryGetValue(model.DefaultModelId ?? "", out var g) ? g : null,
            _ => null,
        };
        if (byId != null) return byId;

        var providerShort = model.Id switch
        {
            "deepseek" => "DS",
            "glm" => "GLM",
            "openai" => "OpenAI",
            "anthropic" => "Claude",
            "google" => "Gemini",
            "qwen" => "Qwen",
            "kimi" => "Kimi",
            "doubao" => "豆包",
            "wenxin" => "文心",
            "hunyuan" => "混元",
            "spark" => "星火",
            "minimax" => "MiniMax",
            "mimo" => "Mimo",
            "tencentcloud" => "腾讯云",
            "groq" => "Groq",
            "xai" => "Grok",
            "mistral" => "Mistral",
            "perplexity" => "PPLX",
            "together" => "Together",
            "cohere" => "Cohere",
            "kth-relay" => "中转",
            _ => null,
        };
        if (providerShort != null) return providerShort;
        return string.IsNullOrWhiteSpace(model.DefaultModelId) ? model.Name : model.DefaultModelId;
    }

    /// <summary>品牌图标（未知 provider → 通用链接形，BrandIcons 内无该 id 时的兜底由消费方画）。</summary>
    internal static System.Windows.Shapes.Path? Icon(AIModelInfo model, double size) =>
        BrandIcons.Create(model.Id, size);

    /// <summary>选择器行 / 当前模型行的完整展示的**文本部分**（图标由消费方配，见 BrandIcons / UiIcons）。
    /// 侧栏面板最窄约 97px：展示串要能整行放下（2026-09-21 实机截图确认 "DS 4.1 FLASH" 被面板右缘截断成 "DS 4.1 FLA"）。
    /// 历史形态 <c>Display()</c> 返回"emoji+空格+简写"，emoji 禁令后拆为 Icon+Short 两件套。</summary>
    internal static string Display(AIModelInfo model) => Short(model);

    /// <summary>
    /// 下拉/行用的**完整展示内容**（图标 + 简写，横向排列）——AIChatDialog 等巨类只调这里，
    /// 不自建（巨类冻结只减不增）。custom 判据是 <c>Region</c>（与 Short 一致）。
    /// </summary>
    internal static System.Windows.FrameworkElement CreateDisplayContent(AIModelInfo model, double iconSize = 14)
    {
        var panel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var icon = Icon(model, iconSize);
        if (icon != null) { icon.Margin = new System.Windows.Thickness(0, 0, 6, 0); panel.Children.Add(icon); }
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = Short(model),
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        });
        return panel;
    }
}
