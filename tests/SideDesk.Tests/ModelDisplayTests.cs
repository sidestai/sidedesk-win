using SideDesk.Controls;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>模型展示名单测（#81）：logo + 简写映射、deepseek 版本细分、自定义模型回退。</summary>
public class ModelDisplayTests
{
    [Fact]
    public void DeepSeek_按模型ID带版本简写()
    {
        var flash = new AIModelInfo { Id = "deepseek", Name = "深度求索 (DeepSeek)", DefaultModelId = "deepseek-flash", Region = "cn" };
        Assert.Equal("🐋 DS 4.1 FLASH", ModelDisplay.Display(flash));
        var pro = new AIModelInfo { Id = "deepseek", Name = "深度求索 (DeepSeek)", DefaultModelId = "deepseek-v4-pro", Region = "cn" };
        Assert.Equal("🐋 DS V4 Pro", ModelDisplay.Display(pro));
    }

    [Fact]
    public void 常见家_缩写映射()
    {
        Assert.Equal("✳️ Claude", ModelDisplay.Display(new AIModelInfo { Id = "anthropic", Name = "Anthropic (Claude)", DefaultModelId = "claude-sonnet-4" }));
        Assert.Equal("✨ Gemini", ModelDisplay.Display(new AIModelInfo { Id = "google", Name = "Google Gemini", DefaultModelId = "gemini-2.0-flash" }));
        Assert.Equal("🌙 Kimi", ModelDisplay.Display(new AIModelInfo { Id = "kimi", Name = "月之暗面 (Kimi)", DefaultModelId = "moonshot-v1-8k" }));
    }

    [Fact]
    public void 自定义模型_用户起名优先_未知家logo回退()
    {
        var custom = new AIModelInfo { Id = "custom-ab12", Name = "我的DeepSeek", DefaultModelId = "ds-r1", Region = "custom" };
        Assert.Equal("🔗 我的DeepSeek", ModelDisplay.Display(custom));
        // 未知非自定义 provider → 模型 ID 作简写
        var unknown = new AIModelInfo { Id = "newvendor", Name = "新厂商", DefaultModelId = "nv-x1", Region = "intl" };
        Assert.Equal("🔗 nv-x1", ModelDisplay.Display(unknown));
    }
}
