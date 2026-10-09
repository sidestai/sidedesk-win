using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// DSH AI 按钮接管链路的进程级 E2E（#514 场景 C 补齐）：此前「SidecarState 未就绪 →
    /// 静默不提示」分支只有单测（DshAiChatLauncherTests），E2E 无法构造——本套经
    /// /test/dsh/* 路由在真实应用进程里武装边车故障并触发接管，断言不误报「未安装」。
    /// </summary>
    [Trait("Category", "Integration")]
    public class DshAiButtonE2ETests
    {
        private static async Task<Newtonsoft.Json.Linq.JObject> PostAsync(ProcessHost host, string path, string json)
        {
            using var resp = await host.Http.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
            Assert.True(resp.IsSuccessStatusCode, $"{path} -> {(int)resp.StatusCode}");
            var body = await resp.Content.ReadAsStringAsync();
            return Newtonsoft.Json.Linq.JObject.Parse(body);
        }

        [Fact]
        public async Task E2E_场景C_边车未就绪_接管静默不误报未安装()
        {
            using var host = await ProcessHost.StartAsync();

            // 武装边车故障：产物路径指到不存在路径 → EnsureStartedAsync 快速失败 → OpenWithStateAsync 回 null
            await PostAsync(host, "/test/dsh/sidecar", """{"ready":false}""");

            var outcome = await PostAsync(host, "/test/dsh/ai-button", """{"mode":"dsh"}""");

            // 场景 C 验收：状态未知（null）时**静默**——既不弹「未安装」也不崩
            Assert.Null(outcome.Value<string>("state"));
            Assert.Equal(0, outcome.Value<int>("prompts"));

            // lastoutcome 路由同口径可读（E2E 轮询/复查用）
            using var probe = await host.Http.GetAsync("/test/dsh/lastoutcome");
            var again = Newtonsoft.Json.Linq.JObject.Parse(await probe.Content.ReadAsStringAsync());
            Assert.Null(again.Value<string>("state"));
            Assert.Equal(0, again.Value<int>("prompts"));
        }

        [Fact]
        public async Task E2E_非dsh模式_接管返回false_不触发DSH链路()
        {
            using var host = await ProcessHost.StartAsync();
            await PostAsync(host, "/test/dsh/sidecar", """{"ready":false}""");

            using var resp = await host.Http.PostAsync("/test/dsh/ai-button",
                new StringContent("""{"mode":"web"}""", Encoding.UTF8, "application/json"));

            // web 模式不被接管 → 400（TryTakeOver false），DSH 链路完全不启动
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, resp.StatusCode);
        }
    }
}
