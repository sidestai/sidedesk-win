using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 语言切换 E2E（#150 尾巴）：真实应用进程里经 test-mode 专用端点 /test/lang 驱动
/// Lang.Apply，断言当前语言切换与样例文案随语言变化——#157 刷新链路的入口验证。
/// （test-mode 数据目录一次性，测试结束语言状态随目录销毁，不留痕。）
/// </summary>
[Trait("Category", "Integration")]
[Trait("Resource", "Service")]
public class LanguageSwitchE2ETests
{
    [Fact]
    public async Task 切换语言_current与sample随语言变化_且可切回()
    {
        using var host = await ProcessHost.StartAsync();

        var r1 = await host.Http.GetAsync("/test/lang");
        r1.EnsureSuccessStatusCode();
        using var j1 = System.Text.Json.JsonDocument.Parse(await r1.Content.ReadAsStringAsync());
        var original = j1.RootElement.GetProperty("current").GetString();
        var sample1 = j1.RootElement.GetProperty("sample").GetString();

        // 目标必须 ∈ Supported（端点对不支持的语言 400）；避开当前语言
        var target = original == "en" ? "ja" : "en";

        var resp = await host.Http.PostAsync("/test/lang",
            new StringContent($"{{\"lang\":\"{target}\"}}", Encoding.UTF8, "application/json"));
        resp.EnsureSuccessStatusCode();

        using var jp = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var applied = jp.RootElement.GetProperty("current").GetString();
        Assert.NotEqual(original, applied);                       // 语言真的切了

        using var j2 = System.Text.Json.JsonDocument.Parse(
            await (await host.Http.GetAsync("/test/lang")).Content.ReadAsStringAsync());
        Assert.Equal(applied, j2.RootElement.GetProperty("current").GetString());   // 状态一致
        Assert.NotEqual(sample1, j2.RootElement.GetProperty("sample").GetString()); // 文案随语言变化

        // 切回原语言（不留痕）
        await host.Http.PostAsync("/test/lang",
            new StringContent($"{{\"lang\":\"{original}\"}}", Encoding.UTF8, "application/json"));
    }

    [Fact]
    public async Task 不支持的语言_400并回显supported()
    {
        using var host = await ProcessHost.StartAsync();
        var resp = await host.Http.PostAsync("/test/lang",
            new StringContent("{\"lang\":\"xx-YY\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("xx-YY", body);
        Assert.Contains("supported", body);
    }
}
