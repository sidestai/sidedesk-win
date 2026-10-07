using SideDesk.Services.AgentGateway;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AgentGatewayClient 单测（#65）：本地前缀检查语义（与边车 TASK_PREFIXES 对齐）。
/// 下发/SSE 走真机冒烟（边车 + 真实 claude），不在单测拉起子进程。
/// </summary>
[Collection("AiConfigSeam")]   // 与 TavernAiPluginE2ETests 串行：共享 AppContainer 内的 AIConfigService 实例，避免并行改写选中模型导致偶发（fixes #215）
public class AgentGatewayClientTests
{
    // 测试宿主没有 App.OnStartup 的装配：BuildDispatchPayload 内部经 AppContainer.Resolve 取 AIConfigService，需先登记
    static AgentGatewayClientTests() => SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.AIConfigService());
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
        Assert.Equal("deepseek-flash", env["ANTHROPIC_MODEL"]);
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

    [Fact]
    public void 下发载荷_无令牌_不注入env但带chat凭据()
    {
        // 无 [provider] 令牌：env 必须为空（否则会把 claude CLI 默认重定向到第三方端点），
        // chat 凭据按默认 provider（deepseek）生成——聊天路径需要
        var (task, env, chat) = AgentGatewayClient.BuildDispatchPayload("记忆存储用了什么方案");
        Assert.Equal("记忆存储用了什么方案", task);
        Assert.Null(env);
        // 本机已配置 key 时 chat 非空；未配置环境此断言退化为 null 也成立
        if (chat != null)
        {
            // 不硬编码 "deepseek"——本机选中的模型可能是自定义模型（#301），
            // 按 SelectedModelId 动态取期望值，验证行为而非特定配置
            var expectedProvider = SideDesk.Composition.AppContainer.Resolve<SideDesk.Services.AIConfigService>().GetConfig().SelectedModelId ?? "deepseek";
            Assert.Equal(expectedProvider, chat["provider"]);
            Assert.StartsWith("sk-", (string)chat["apiKey"]!);
        }
    }

    [Fact]
    public void 下发载荷_带令牌_env与chat同provider()
    {
        var (task, env, chat) = AgentGatewayClient.BuildDispatchPayload("[deepseek] 修复bug");
        // 令牌剥离是纯函数，无条件断言
        Assert.Equal("修复bug", task);
        // env/chat 依赖本机密钥库（CI 无 key 时为空，注入映射断言退化跳过——与上一用例同款处理；
        // 映射本身由 BuildProviderEnv 的独立用例覆盖，不依赖 key）
        if (env != null)
        {
            Assert.Equal("https://api.deepseek.com/anthropic", env["ANTHROPIC_BASE_URL"]);
            Assert.NotNull(chat);
            Assert.Equal("deepseek", chat!["provider"]);
        }
    }

    /// <summary>终态记账分类（ADR-0018 缺口②/§7 收口）：cancelled=用户主动停止不触发回落；
    /// null（流结束无终态）= 边界失败——「流关闭即成功」历史缺陷的回归钉。</summary>
    [Theory]
    [InlineData("done", true)]
    [InlineData("cancelled", true)]
    [InlineData("failed", false)]
    public void 终态分类_三种终态各归其位(string kind, bool completed)
    {
        var (completed2, _) = AgentGatewayClient.ClassifyOutcome(new AgentGatewayClient.AgentEvent(kind, null, null, 0));
        Assert.Equal(completed, completed2);
    }

    [Fact]
    public void 流结束无终态_边界失败绝不成功()
    {
        var (completed, reason) = AgentGatewayClient.ClassifyOutcome(null);
        Assert.False(completed);
        Assert.Contains("终态", reason);
    }

    [Fact]
    public void 未知终态_按失败处理()
    {
        var (completed, _) = AgentGatewayClient.ClassifyOutcome(new AgentGatewayClient.AgentEvent("mystery", null, null, 0));
        Assert.False(completed);
    }

    #region 会话事件解析（#363 /sessions）

    [Theory]

    [InlineData("{\"kind\":\"text_delta\",\"arg\":\"你好\"}", "text_delta", "你好")]

    [InlineData("{\"kind\":\"tool_call\",\"arg\":\"Bash, Read\"}", "tool_call", "Bash, Read")]

    [InlineData("{\"kind\":\"session_init\",\"arg\":\"sess-1\"}", "session_init", "sess-1")]

    [InlineData("{\"kind\":\"failed\",\"arg\":\"boom\"}", "failed", "boom")]

    public void 会话事件解析_kind与arg(string payload, string kind, string arg)

    {

        var ev = AgentGatewayClient.ParseSessionEventLine("data: " + payload);

        Assert.NotNull(ev);

        Assert.Equal(kind, ev.Kind);

        Assert.Equal(arg, ev.Arg);

    }



    [Fact]

    public void 会话事件解析_done带耗时与轮数()

    {

        var ev = AgentGatewayClient.ParseSessionEventLine("data: {\"kind\":\"done\",\"seconds\":2.5,\"turns\":3}");

        Assert.NotNull(ev);

        Assert.Equal(2.5, ev.Seconds);

        Assert.Equal(3, ev.Turns);

    }

    [Fact]

    public void 会话事件解析_permission_request带选项与requestId()

    {

        var payload = "{\"kind\":\"permission_request\",\"arg\":\"bash\",\"requestId\":\"perm-1\",\"options\":[{\"optionId\":\"allow-once\",\"kind\":\"allow_once\",\"name\":\"Allow once\"},{\"optionId\":\"allow-session\",\"kind\":\"allow_session\",\"name\":\"Allow session\"}]}";

        var ev = AgentGatewayClient.ParseSessionEventLine("data: " + payload);

        Assert.NotNull(ev);

        Assert.Equal("permission_request", ev.Kind);

        Assert.Equal("bash", ev.Arg);

        Assert.Equal("perm-1", ev.RequestId);

        Assert.NotNull(ev.Options);

        Assert.Equal(2, ev.Options!.Count);

        Assert.Equal("allow-once", ev.Options[0].OptionId);

        Assert.Equal("Allow once", ev.Options[0].Name);

    }

    [Fact]

    public void 会话事件解析_permission_request无选项时Options为null()

    {

        var ev = AgentGatewayClient.ParseSessionEventLine("data: {\"kind\":\"permission_request\",\"arg\":\"tool\",\"requestId\":\"r1\"}");

        Assert.NotNull(ev);

        Assert.Null(ev.Options);

        Assert.Equal("r1", ev.RequestId);

    }



    [Theory]

    [InlineData("data: {\"kind\":\"mystery\"}")]   // 未知 kind 不落白名单

    [InlineData("data: not-json")]                    // 坏 JSON

    [InlineData(": comment")]                         // SSE 注释行

    [InlineData("")]                                  // 空行

    [InlineData("event: message")]                    // 非 data 行

    public void 会话事件解析_非事件行返回null(string line)

    {

        Assert.Null(AgentGatewayClient.ParseSessionEventLine(line));

    }

    #endregion
}
