using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 网关模型目录单测（#507）：响应解析（OpenAI 兼容 /models）→ 过滤 embedding 类 → 去重排序；
/// URL 拼接（带版本段/根路径两种网关形态）；缓存写入与回落；SelectCustomModel 的模型级选择语义。
/// 传输层经 HttpFactory 注入 stub，不联网。
/// </summary>
public class GatewayModelCatalogTests : IDisposable
{
    public GatewayModelCatalogTests()
    {
        GatewayModelCatalogService.ResetCache();
    }

    public void Dispose()
    {
        GatewayModelCatalogService.HttpFactory = () => new HttpClient(); // 恢复真实工厂
        GatewayModelCatalogService.ResetCache();
    }

    private static AIModelInfo Gateway(string baseUrl = "http://gw.test:8081") => new()
    {
        Id = "custom-ab12",
        Name = "KTH 网关",
        ApiBaseUrl = baseUrl,
        DefaultModelId = "glm-5.3-flash",
        Region = "custom",
    };

    // ==================== 解析与过滤 ====================

    [Fact]
    public void 解析_models响应_过滤embedding类_排序去重()
    {
        // KTH 网关实测形态（2026-10-08）：chat 模型 + siliconflow 的 embedding/VL 类混列
        var json = """
        {"data":[
          {"id":"glm-5.3-flash","owned_by":"zhipu"},
          {"id":"deepseek-v4-pro","owned_by":"deepseek"},
          {"id":"glm-5.3","owned_by":"zhipu"},
          {"id":"BAAI/bge-large-zh-v1.5","owned_by":"siliconflow"},
          {"id":"Qwen/Qwen3-Embedding-8B","owned_by":"siliconflow"},
          {"id":"some-rerank-v2","owned_by":"x"},
          {"id":"glm-5.3","owned_by":"zhipu"}
        ],"object":"list"}
        """;
        var list = GatewayModelCatalogService.ParseModelIds(json);

        Assert.Equal(new[] { "deepseek-v4-pro", "glm-5.3", "glm-5.3-flash" }, list.Select(e => e.ModelId).ToArray());
    }

    [Fact]
    public void 过滤判据_embed与rerank与bge前缀都不算对话模型()
    {
        Assert.False(GatewayModelCatalogService.IsChatModel("BAAI/bge-m3"));
        Assert.False(GatewayModelCatalogService.IsChatModel("Qwen/Qwen3-Embedding-8B"));
        Assert.False(GatewayModelCatalogService.IsChatModel("text-embedding-3-small"));
        Assert.False(GatewayModelCatalogService.IsChatModel("bge-reranker-v2-m3"));
        Assert.True(GatewayModelCatalogService.IsChatModel("glm-5.3-flash"));
        Assert.True(GatewayModelCatalogService.IsChatModel("deepseek-flash"));
        Assert.True(GatewayModelCatalogService.IsChatModel("claude-sonnet-5-5"));
    }

    [Fact]
    public void 解析_非法JSON或无data字段_返回空列表不抛()
    {
        Assert.Empty(GatewayModelCatalogService.ParseModelIds("not json"));
        Assert.Empty(GatewayModelCatalogService.ParseModelIds("""{"object":"list"}"""));
        Assert.Empty(GatewayModelCatalogService.ParseModelIds("""{"data":null}"""));
    }

    [Fact]
    public void 解析_name字段缺失时展示名回退模型ID()
    {
        var list = GatewayModelCatalogService.ParseModelIds("""{"data":[{"id":"m-1"}]}""");
        var e = Assert.Single(list);
        Assert.Equal("m-1", e.ModelId);
        Assert.Equal("m-1", e.DisplayName);
    }

    // ==================== URL 拼接 ====================

    [Fact]
    public void URL拼接_带版本段只补models_根路径补v1()
    {
        // KTH 生产机网关形态：根路径（无 /v1）
        Assert.Equal("http://202.105.23.193:8081/v1/models", GatewayModelCatalogService.BuildModelsUrl("http://202.105.23.193:8081"));
        // one-api/new-api 常见形态：已带 /v1
        Assert.Equal("https://gw.example/v1/models", GatewayModelCatalogService.BuildModelsUrl("https://gw.example/v1"));
        Assert.Equal("https://gw.example/v1/models", GatewayModelCatalogService.BuildModelsUrl("https://gw.example/v1/"));
        // /v1beta 等变体段（与 BuildChatCompletionsUrl 同判据）
        Assert.Equal("https://g.example/v1beta/models", GatewayModelCatalogService.BuildModelsUrl("https://g.example/v1beta"));
    }

    // ==================== 拉取（stub 传输） ====================

    private static HttpClient StubClient(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new StubHandler(responder));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public async Task 拉取成功_带Bearer鉴权_写缓存()
    {
        HttpRequestMessage? seen = null;
        GatewayModelCatalogService.HttpFactory = () => StubClient(req =>
        {
            seen = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"glm-5.3"},{"id":"glm-5.3-flash"}]}""", Encoding.UTF8, "application/json"),
            };
        });

        var svc = new GatewayModelCatalogService();
        var list = await svc.FetchAsync(Gateway(), "mrkop-test");

        Assert.Equal(2, list.Count);
        Assert.NotNull(seen);
        Assert.Equal("http://gw.test:8081/v1/models", seen!.RequestUri!.ToString());
        Assert.Equal("Bearer mrkop-test", seen.Headers.Authorization!.ToString());
        // 缓存已写（gateway id 为键）
        Assert.Equal(2, GatewayModelCatalogService.LoadCached("custom-ab12").Count);
    }

    [Fact]
    public async Task 拉取失败_HTTP错误或网络异常_返回空列表不写缓存()
    {
        GatewayModelCatalogService.HttpFactory = () => StubClient(_ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var svc = new GatewayModelCatalogService();
        var list = await svc.FetchAsync(Gateway(), "bad-key");
        Assert.Empty(list);
        Assert.Empty(GatewayModelCatalogService.LoadCached("custom-ab12"));

        // 网络层异常同样不抛
        GatewayModelCatalogService.HttpFactory = () => StubClient(_ => throw new HttpRequestException("connection refused"));
        var list2 = await svc.FetchAsync(Gateway(), "k");
        Assert.Empty(list2);
    }

    [Fact]
    public async Task 拉取_未配置base或key_直接空列表不发请求()
    {
        HttpRequestMessage? seen = null;
        GatewayModelCatalogService.HttpFactory = () => StubClient(req => { seen = req; return new HttpResponseMessage(HttpStatusCode.OK); });

        var svc = new GatewayModelCatalogService();
        Assert.Empty(await svc.FetchAsync(Gateway(), ""));
        var noBase = Gateway();
        noBase.ApiBaseUrl = "";
        Assert.Empty(await svc.FetchAsync(noBase, "k"));
        Assert.Null(seen);
    }

    [Fact]
    public void 缓存_空列表不覆盖已有缓存_副本隔离()
    {
        GatewayModelCatalogService.SaveCache("g1", new List<GatewayModelEntry> { new() { ModelId = "m1" } });
        // 失败态（空列表）不覆盖
        GatewayModelCatalogService.SaveCache("g1", new List<GatewayModelEntry>());
        Assert.Single(GatewayModelCatalogService.LoadCached("g1"));

        // LoadCached 返回副本：外部改不动缓存
        var copy = GatewayModelCatalogService.LoadCached("g1");
        copy.Clear();
        Assert.Single(GatewayModelCatalogService.LoadCached("g1"));
    }

    // ==================== 模型级选择语义（AIConfigService） ====================

    [Fact]
    public void SelectCustomModel_选中网关与具体模型_CustomModelId贯通()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sidedesk-kth-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var ai = new AIConfigService { DirOverride = dir };
            var gw = ai.AddOrUpdateCustomModel(Gateway(), "mrkop-test");

            ai.SelectCustomModel(gw, "glm-5.3");

            var cfg = ai.GetConfig();
            Assert.Equal("custom-ab12", cfg.SelectedModelId);
            Assert.Equal("glm-5.3", cfg.CustomModelId);
            // 生效模型 ID = CustomModelId（chat 路径下发值）
            Assert.Equal("glm-5.3", ai.GetEffectiveModelId(gw));

            // 切回厂商默认语义：CustomModelId 清空即回默认款
            ai.SelectModel(gw.Id);
            Assert.Equal(string.Empty, ai.GetConfig().CustomModelId);
            Assert.Equal("glm-5.3-flash", ai.GetEffectiveModelId(gw));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响用例 */ }
        }
    }
}
