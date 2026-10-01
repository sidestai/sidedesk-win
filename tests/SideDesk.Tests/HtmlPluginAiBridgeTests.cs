using System.Linq;
using Newtonsoft.Json.Linq;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// HTML 插件 AI 代理桥（issue #187）。三组：
    /// <list type="bullet">
    /// <item><b>权限门禁</b>——manifest 未声明 permissions:["ai"] 必须拒绝（默认拒绝原则）；</item>
    /// <item><b>参数校验</b>——合法形状放行并补缺省值，畸形形状一律报错（错误信息直接回给插件，必须可读）；</item>
    /// <item><b>请求构造与响应解析</b>——OpenAI 兼容形状，state 缺失/畸形不抛异常。</item>
    /// </list>
    /// </summary>
    public class HtmlPluginAiBridgeTests
    {
        private static PluginConfig ConfigWith(params string[] permissions) =>
            new PluginConfig { Id = "t", Permissions = permissions.ToList() };

        // ---------- 权限门禁 ----------

        [Fact]
        public void 未声明权限_拒绝()
        {
            Assert.False(HtmlPluginAiBridge.HasPermission(ConfigWith()));
        }

        [Fact]
        public void 声明了ai权限_放行()
        {
            Assert.True(HtmlPluginAiBridge.HasPermission(ConfigWith("ai")));
        }

        [Fact]
        public void 权限名大小写不敏感_其他权限不放行()
        {
            Assert.True(HtmlPluginAiBridge.HasPermission(ConfigWith("AI")));
            Assert.False(HtmlPluginAiBridge.HasPermission(ConfigWith("storage", "network")));
        }

        [Fact]
        public void 配置为null_拒绝()
        {
            Assert.False(HtmlPluginAiBridge.HasPermission(null));
        }

        // ---------- 参数校验 ----------

        [Fact]
        public void 合法参数_通过并补缺省值()
        {
            var param = new JObject
            {
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "system", ["content"] = "你是主持人" },
                    new JObject { ["role"] = "user", ["content"] = "我推门进去" },
                },
            };
            var error = HtmlPluginAiBridge.TryParseParams(param, out var request);

            Assert.Null(error);
            Assert.NotNull(request);
            Assert.Equal(2, request!.Messages.Count);
            Assert.Equal(0.8, request.Temperature);       // 叙事缺省温度
            Assert.Equal(2048, request.MaxTokens);        // 叙事缺省长度
        }

        [Fact]
        public void 显式温度与长度_按传入值()
        {
            var param = new JObject
            {
                ["messages"] = new JArray { new JObject { ["role"] = "user", ["content"] = "hi" } },
                ["temperature"] = 1.4,
                ["maxTokens"] = 512,
            };
            var error = HtmlPluginAiBridge.TryParseParams(param, out var request);

            Assert.Null(error);
            Assert.Equal(1.4, request!.Temperature);
            Assert.Equal(512, request.MaxTokens);
        }

        [Fact]
        public void 非对象参数_拒绝()
        {
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(null, out _));
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(new JValue("x"), out _));
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(new JArray(), out _));
        }

        [Fact]
        public void messages缺失或空_拒绝()
        {
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(new JObject(), out _));
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(
                new JObject { ["messages"] = new JArray() }, out _));
        }

        [Fact]
        public void messages元素畸形_拒绝()
        {
            var param = new JObject
            {
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "user" },          // 缺 content
                    "not-an-object",                            // 非对象元素
                }
            };
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(param, out _));
        }

        [Fact]
        public void 温度越界或非数字_拒绝()
        {
            JObject WithTemp(JToken t) => new JObject
            {
                ["messages"] = new JArray { new JObject { ["role"] = "user", ["content"] = "x" } },
                ["temperature"] = t,
            };
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(WithTemp(new JValue(2.1)), out _));
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(WithTemp(new JValue(-0.1)), out _));
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(WithTemp(new JValue("hot")), out _));
        }

        [Fact]
        public void maxTokens越界_拒绝()
        {
            JObject WithTokens(int n) => new JObject
            {
                ["messages"] = new JArray { new JObject { ["role"] = "user", ["content"] = "x" } },
                ["maxTokens"] = n,
            };
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(WithTokens(8), out _));
            Assert.NotNull(HtmlPluginAiBridge.TryParseParams(WithTokens(8193), out _));
        }

        // ---------- 请求构造与响应解析 ----------

        [Fact]
        public void 请求体_OpenAI兼容形状_不携带任何密钥()
        {
            var request = new HtmlPluginAiBridge.AiChatRequest(
                new JArray { new JObject { ["role"] = "user", ["content"] = "hi" } }, 0.5, 128);

            var body = JObject.Parse(HtmlPluginAiBridge.BuildRequestBody(request, "deepseek-flash"));

            Assert.Equal("deepseek-flash", body.Value<string>("model"));
            Assert.Equal(0.5, body.Value<double>("temperature"));
            Assert.Equal(128, body.Value<int>("max_tokens"));
            Assert.NotNull(body["messages"]);
            Assert.False(body.ToString().Contains("Bearer", System.StringComparison.Ordinal));
        }

        [Fact]
        public void 响应解析_取正文()
        {
            var json = new JObject
            {
                ["choices"] = new JArray
                {
                    new JObject { ["message"] = new JObject { ["content"] = "你推开门，酒馆的暖气扑面而来。" } }
                }
            }.ToString();
            Assert.Equal("你推开门，酒馆的暖气扑面而来。", HtmlPluginAiBridge.ExtractContent(json));
        }

        [Fact]
        public void 响应畸形_返回null不抛异常()
        {
            Assert.Null(HtmlPluginAiBridge.ExtractContent("{}"));
            Assert.Null(HtmlPluginAiBridge.ExtractContent("not-json"));
            Assert.Null(HtmlPluginAiBridge.ExtractContent(new JObject
            {
                ["choices"] = new JArray()
            }.ToString()));
        }
    }
}
