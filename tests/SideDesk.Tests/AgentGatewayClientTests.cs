using SideDesk.Services.AgentGateway;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AgentGatewayClient 单测（#65）：本地前缀检查语义（与边车 TASK_PREFIXES 对齐）。
/// 下发/SSE 走真机冒烟（边车 + 真实 claude），不在单测拉起子进程。
/// </summary>
public class AgentGatewayClientTests
{
    [Theory]
    [InlineData("任务 修复登录bug", true)]
    [InlineData("任务：写个脚本", true)]
    [InlineData("任务:分析日志", true)]
    [InlineData("  任务 缩进", true)]
    [InlineData("TASK 修bug", false)]   // 前缀是中文"任务"，英文 TASK 不命中
    [InlineData("今天天气不错", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 任务前缀检查_与边车语义一致(string? text, bool expected)
    {
        Assert.Equal(expected, AgentGatewayClient.LooksLikeTask(text));
    }

    [Theory]
    [InlineData("[deepseek] 修bug", "deepseek", "修bug")]
    [InlineData("[GLM] 分析", "glm", "分析")]
    [InlineData("无令牌任务", null, "无令牌任务")]
    [InlineData("[bad provider] x", null, "[bad provider] x")] // 含空格的非法令牌不剥离
    public void Provider令牌解析(string task, string? expectedProvider, string expectedTask)
    {
        var (provider, remaining) = AgentGatewayClient.ExtractProviderToken(task);
        Assert.Equal(expectedProvider, provider);
        Assert.Equal(expectedTask, remaining);
    }

    [Fact]
    public void DeepSeek注入映射_三套通路齐全()
    {
        var env = AgentGatewayClient.BuildProviderEnv("deepseek", "sk-x");
        Assert.Equal("sk-x", env["DEEPSEEK_API_KEY"]);
        Assert.Equal("https://api.deepseek.com/anthropic", env["ANTHROPIC_BASE_URL"]);
        Assert.Equal("sk-x", env["ANTHROPIC_AUTH_TOKEN"]);
        Assert.Equal("deepseek-chat", env["ANTHROPIC_MODEL"]);
        Assert.Equal("https://api.deepseek.com/v1", env["OPENAI_BASE_URL"]);
        Assert.Equal("sk-x", env["OPENAI_API_KEY"]);
    }

    [Fact]
    public void 注入映射_标准家与未知回退()
    {
        Assert.Equal("sk-o", AgentGatewayClient.BuildProviderEnv("openai", "sk-o")["OPENAI_API_KEY"]);
        Assert.Equal("sk-a", AgentGatewayClient.BuildProviderEnv("anthropic", "sk-a")["ANTHROPIC_API_KEY"]);
        Assert.Equal("sk-g", AgentGatewayClient.BuildProviderEnv("qwen", "sk-g")["DASHSCOPE_API_KEY"]);
        Assert.Equal("sk-u", AgentGatewayClient.BuildProviderEnv("newvendor", "sk-u")["NEWVENDOR_API_KEY"]);
    }
}
