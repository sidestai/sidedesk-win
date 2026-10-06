using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// chat/completions 端点拼接（fixes #293）：base 已带版本段时不得重复拼 /v1，
/// 统一入口 <see cref="AIConfigService.BuildChatCompletionsUrl"/> 覆盖全链路 5 个调用点。
/// 纯函数，不触碰 AIConfigService 持久化状态，无需隔离。
/// </summary>
public class AiChatUrlBuilderTests
{
    [Theory]
    // base 无版本段 → 补默认 /v1
    [InlineData("https://api.deepseek.com", "https://api.deepseek.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://dashscope.aliyuncs.com/compatible-mode", "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions")]
    // base 已以 /v1 结尾 → 不重复拼（本 issue 的 example.test/v1 场景）
    [InlineData("https://example.test/v1", "https://example.test/v1/chat/completions")]
    [InlineData("https://api.moonshot.cn/v1", "https://api.moonshot.cn/v1/chat/completions")]
    [InlineData("https://api.moonshot.cn/v1/", "https://api.moonshot.cn/v1/chat/completions")]
    [InlineData("https://api.cohere.ai/compatibility/v1", "https://api.cohere.ai/compatibility/v1/chat/completions")]
    // base 已带其它版本段（/v2 /v3 /v4）→ 只补 /chat/completions
    [InlineData("https://qianfan.baidubce.com/v2", "https://qianfan.baidubce.com/v2/chat/completions")]
    [InlineData("https://ark.cn-beijing.volces.com/api/v3", "https://ark.cn-beijing.volces.com/api/v3/chat/completions")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4/chat/completions")]
    // 空输入不炸（调用点已前置守卫非空 base，此处仅保证不抛异常）
    [InlineData("", "/v1/chat/completions")]
    public void 端点拼接_已带版本段不重复拼v1(string baseUrl, string expected)
    {
        Assert.Equal(expected, AIConfigService.BuildChatCompletionsUrl(baseUrl));
    }

    [Fact]
    public void 端点拼接_null输入_按空串处理不抛()
    {
        Assert.Equal("/v1/chat/completions", AIConfigService.BuildChatCompletionsUrl(null!));
    }
}
