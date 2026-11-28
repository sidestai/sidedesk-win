using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests.Plugins;

/// <summary>
/// 酒馆 AI 游戏插件的**宿主侧端到端**（issue #187 / html-plugin-spec §6.4）。
///
/// <para>与 <see cref="TavernAiPluginManifestTests"/> 的分工：那一侧是静态包契约（manifest 字段与
/// 页面引用文件是否存在）；这一侧把宿主真实跑起来——加载器认包、私有存储存档往返、
/// aiChat 经宿主桥打到本地桩上游取回正文、上游挂掉时返回结构化错误而不是炸掉页面。</para>
///
/// <para><b>为什么不连真模型</b>：E2E 要钉的是"宿主↔插件"这条链路的形状（权限、参数、请求体、
/// 提取正文、失败形态），不是模型质量；真模型既慢又不稳定，还会消耗用户密钥额度。
/// AI 侧一律走 StubHttpServer + 临时自定义模型，用完即恢复用户原本的选中项。</para>
/// </summary>
[Collection("AiConfigSeam")]   // 与 AgentGatewayClientTests 串行：二者共享 AppContainer 内的 AIConfigService 实例，避免并行改写选中模型导致偶发（fixes #215）
public class TavernAiPluginE2ETests
{
    // 测试宿主没有 App.OnStartup 的装配：本组用例直接加载真实插件包，需先登记组合根（ADR-0025）
    static TavernAiPluginE2ETests()
    {
        SideDesk.Composition.AppContainer.Register(() => new PluginLoaderService());
        SideDesk.Composition.AppContainer.Register(() => new SideDesk.Services.AIConfigService());
    }

    private const string PluginId = "tavern-ai-game";
    private const string RelayId = "tavern-e2e-relay";

    private static string PluginDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "plugins", "TavernAI");
            if (File.Exists(Path.Combine(candidate, "plugin.json"))) return candidate;
        }
        throw new InvalidOperationException("未找到 plugins/TavernAI（从测试目录向上 8 层内）");
    }

    // ---------- 宿主加载 ----------

    [Fact]
    public void 宿主加载_包通过校验并注册为HTML插件()
    {
        var loaded = SideDesk.Composition.AppContainer.Resolve<PluginLoaderService>().LoadDevPlugin(PluginDirectory());
        try
        {
            Assert.NotNull(loaded);
            Assert.Equal(PluginId, loaded!.Config.Id);
            Assert.Equal("html", loaded.Config.Mode, ignoreCase: true);
            Assert.IsType<HtmlPluginAdapter>(loaded.Instance);
            // 无 DLL 的 HTML 包：加载阶段就建 WebView2 会让 CI（无 WebView2 运行时）直接红，
            // 因此适配器必须把沙箱推迟到 CreateUI —— 这条断言是"加载 ≠ 渲染"的钉子
            Assert.True(HtmlPluginAiBridge.HasPermission(loaded.Config),
                "酒馆必须声明 ai 权限，否则 aiChat 一律 permissionDenied");
        }
        finally
        {
            SideDesk.Composition.AppContainer.Resolve<PluginLoaderService>().UnloadPlugin(PluginId);
        }
    }

    [Fact]
    public void 未声明ai权限的包_宿主桥默认拒绝()
    {
        // 权限是包级声明而非运行时开关：宿主侧只认 manifest，缺了就是缺了
        var stripped = new PluginConfig { Id = "tavern-stripped", Mode = "html", ApiVersion = 1 };
        Assert.False(HtmlPluginAiBridge.HasPermission(stripped));
    }

    // ---------- aiChat 全链路（宿主桥 → 本地桩上游 → 正文回传） ----------

    [Fact]
    public async Task aiChat_宿主桥代理_拿回叙事正文()
    {
        var reply = "你推开门，酒馆的暖气混着麦香扑面而来。柜台后的老板抬眼看你一眼，没有说话。";
        using var stub = new StubHttpServer(_ => (
            "application/json",
            Encoding.UTF8.GetBytes(new JObject
            {
                ["choices"] = new JArray
                {
                    new JObject { ["message"] = new JObject { ["content"] = reply } },
                },
            }.ToString())));

        await WithStubModelAsync(stub.BaseUrl, async () =>
        {
            var error = HtmlPluginAiBridge.TryParseParams(new JObject
            {
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "system", ["content"] = "你是主持人" },
                    new JObject { ["role"] = "user", ["content"] = "我推门进去" },
                },
            }, out var request);
            Assert.Null(error);
            Assert.NotNull(request);

            var (content, err) = await HtmlPluginAiBridge.ChatAsync(request!);

            Assert.Null(err);
            Assert.Equal(reply, content);
            // 桩确实被访问过（否则上面的正文无从而来——防"根本没发请求就绿"的假阳性）
            Assert.Contains(stub.Log, l => l.Contains("/v1/chat/completions", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task aiChat_上游不可用_返回结构化错误而不抛()
    {
        // 插件页面经桥调用 AI：上游挂了必须拿到可读错误（页面显示提示），绝不能异常击穿
        using var stub = new StubHttpServer(_ => throw new IOException("上游不可达（测试桩）"));

        await WithStubModelAsync(stub.BaseUrl, async () =>
        {
            var error = HtmlPluginAiBridge.TryParseParams(new JObject
            {
                ["messages"] = new JArray { new JObject { ["role"] = "user", ["content"] = "继续" } },
            }, out var request);
            Assert.Null(error);

            var (content, err) = await HtmlPluginAiBridge.ChatAsync(request!);

            Assert.Null(content);
            Assert.False(string.IsNullOrWhiteSpace(err), "失败必须带可读错误说明，供插件页面显示");
        });
    }

    // ---------- 私有存储往返（自动存档） ----------

    [Fact]
    public void 存档往返_游戏进度与设置读回一致()
    {
        var original = HtmlPluginDataStore.DataDirectoryProvider;
        var tempDir = Path.Combine(Path.GetTempPath(), "sidedesk-plugin-data-" + Guid.NewGuid().ToString("N")[..8]);
        HtmlPluginDataStore.DataDirectoryProvider = () => tempDir;
        try
        {
            var saved = new JObject
            {
                ["game"] = new JObject
                {
                    ["scenario"] = "tavern-noir",
                    ["state"] = new JObject { ["hp"] = 8, ["gold"] = 120, ["flags"] = new JArray("met_barkeep") },
                    ["history"] = new JArray
                    {
                        new JObject { ["role"] = "user", ["content"] = "我推门进去" },
                        new JObject { ["role"] = "assistant", ["content"] = "暖气扑面而来" },
                    },
                    ["updatedAt"] = "2026-10-02T03:00:00Z",
                },
                ["settings"] = new JObject { ["temperature"] = 0.9, ["contextTurns"] = 12 },
            };

            HtmlPluginDataStore.Save(PluginId, saved);
            var loaded = HtmlPluginDataStore.Load(PluginId);

            Assert.Equal(saved.ToString(), loaded.ToString());
            // 存档按插件隔离：别的插件读不到酒馆的局
            Assert.Empty(HtmlPluginDataStore.Load("desk-pet"));
        }
        finally
        {
            HtmlPluginDataStore.DataDirectoryProvider = original;
            try { Directory.Delete(tempDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
        }
    }

    // ---------- 夹具 ----------

    /// <summary>
    /// 把"当前选中的对话模型"临时指向本地桩（自定义服务商），用完恢复用户原本的选中项。
    /// 桥的 ChatAsync 只认宿主配置，所以这是让链路真实跑通又不碰用户密钥的唯一入口。
    /// </summary>
    private static async Task WithStubModelAsync(string baseUrl, Func<Task> body)
    {
        // 隔离 AI 配置持久化到临时目录：E2E 改写选中模型不再污染真实 aiconfig.json / 业务库（fixes #215）
        var tempDir = Path.Combine(Path.GetTempPath(), "sidedesk-aiconfig-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        var svc = SideDesk.Composition.AppContainer.Resolve<SideDesk.Services.AIConfigService>();
        var originalOverride = svc.DirOverride;
        svc.DirOverride = tempDir;
        try
        {
            svc.AddOrUpdateCustomModel(new AIModelInfo
            {
                Id = RelayId,
                Name = "E2E 桩上游",
                ApiBaseUrl = baseUrl.TrimEnd('/'),
                DefaultModelId = "stub-model",
                Region = "custom",
            }, apiKey: "sk-e2e-not-a-real-key");
            svc.SelectModel(RelayId);
            Assert.Equal(RelayId, svc.GetSelectedModel().Id);
            await body();
        }
        finally
        {
            try { svc.RemoveCustomModel(RelayId); } catch { /* 桩模型可能未写入，忽略 */ }
            svc.DirOverride = originalOverride;
            try { Directory.Delete(tempDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
        }
    }
}
