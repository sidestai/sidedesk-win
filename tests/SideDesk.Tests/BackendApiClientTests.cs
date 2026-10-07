using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// BackendApiClient 单测（#384）：信封语义与响应映射的逐分支钉死。
/// 分两层 —— <see cref="BackendApiClient.ParseEnvelope"/> 是纯函数，穷举状态码 × 业务码；
/// Send* 三个通道用注入的 <see cref="HttpMessageHandler"/> 走通真实调用链（含映射失败回落）。
///
/// 三条不变量是本组用例的主轴：
/// ① <c>Ok</c> 只在 HTTP 成功且 code==200 时为真；
/// ② 认证失败（HTTP 401/403 或业务 code 401/403）置标记，HTTP 成功且业务非认证失败复位标记；
/// ③ **失败必回落、异常不出边界** —— 业务失败与畸形 payload 都不得把异常抛给调用方。
/// </summary>
public class BackendApiClientTests
{
    private const string OkListBody = "{\"code\":200,\"msg\":\"ok\",\"data\":[{\"id\":1}]}";

    // ---------- 测试用 handler：按队列返回预置响应 ----------

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _queue;
        public int Calls { get; private set; }

        public FakeHandler(params HttpResponseMessage[] responses) => _queue = new Queue<HttpResponseMessage>(responses);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var resp = _queue.Count > 0
                ? _queue.Dequeue()
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            return Task.FromResult(resp);
        }
    }

    private static HttpResponseMessage Resp(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static BackendApiClient Client(params HttpResponseMessage[] responses)
        => new("[Test]", TimeSpan.FromSeconds(5), new FakeHandler(responses));

    // ================= ParseEnvelope（纯函数） =================

    [Fact]
    public void 业务成功_Ok为真且取到data与msg()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, OkListBody);

        Assert.True(r.Ok);
        Assert.Equal("ok", r.Msg);
        Assert.NotNull(r.Data);
        Assert.Single((JArray)r.Data!);
    }

    [Fact]
    public void 业务成功_复位认证标记()
        => Assert.False(BackendApiClient.ParseEnvelope(HttpStatusCode.OK, OkListBody).AuthFlag);

    [Fact]
    public void 业务成功但无data_data为null()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "{\"code\":200}");

        Assert.True(r.Ok);
        Assert.Null(r.Data);
        Assert.Equal("", r.Msg);
    }

    /// <summary>回归守卫（评审发现）：旧三处 ParseResponseTokenAsync 都写 `if (bizCode != 200) return null;`，
    /// 调用方只判 data 的存在性、不看成功标志 —— 这条守卫丢了会把「后端报错但捎带 data」渲染成真实数据。</summary>
    [Fact]
    public void 业务失败但data非空_Data必须置null()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK,
            "{\"code\":500,\"msg\":\"服务异常\",\"data\":[{\"id\":1}]}");

        Assert.False(r.Ok);
        Assert.False(r.AuthFlag);       // 复位：这一次不是认证问题
        Assert.Equal("服务异常", r.Msg);
        Assert.Null(r.Data);            // ← 守卫
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public void 业务码认证失败_Ok为假且置标记并保留后端msg(int code)
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, $"{{\"code\":{code},\"msg\":\"登录已过期\",\"data\":null}}");

        Assert.False(r.Ok);
        Assert.True(r.AuthFlag);
        Assert.Equal("登录已过期", r.Msg);
        Assert.Null(r.Data);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public void HTTP认证失败_Ok为假且置标记(int status)
    {
        var r = BackendApiClient.ParseEnvelope((HttpStatusCode)status, "");

        Assert.False(r.Ok);
        Assert.True(r.AuthFlag);
        Assert.Null(r.Data);
    }

    [Fact]
    public void HTTP非认证错误_不Ok且不改写标记()
        => Assert.Null(BackendApiClient.ParseEnvelope(HttpStatusCode.InternalServerError, "").AuthFlag);

    [Fact]
    public void 缺code字段_按0处理_不Ok且复位标记()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "{\"msg\":\"没有 code\"}");

        Assert.False(r.Ok);
        Assert.False(r.AuthFlag);
        Assert.Equal("没有 code", r.Msg);
    }

    [Fact]
    public void 响应体非JSON_抛出_交由调用方按传输失败处理()
        => Assert.ThrowsAny<Exception>(
            () => BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "<html>502 Bad Gateway</html>"));

    [Fact]
    public void data是对象_原样返回不被包装()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "{\"code\":200,\"data\":{\"friendCode\":\"AB12\"}}");

        Assert.Equal("AB12", r.Data?["friendCode"]?.Value<string>());
    }

    // ================= Send* 三个通道（注入 handler 走真实调用链） =================

    [Fact]
    public async Task SendListAsync_正常数组_映射为目标类型()
    {
        var list = await Client(Resp(HttpStatusCode.OK, OkListBody)).SendListAsync<Team>(HttpMethod.Get, "/api/team/list");

        Assert.NotNull(list);
        Assert.Single(list!);
        Assert.Equal("1", list![0].Id);
    }

    [Fact]
    public async Task SendListAsync_data非数组_回落null()
    {
        var list = await Client(Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":{}}")).SendListAsync<Team>(HttpMethod.Get, "/api/x");

        Assert.Null(list);
    }

    /// <summary>回归守卫（评审发现）：重构前 ToObject 在各方法的 try 内、异常回落；改由共用骨架承载后必须显式接住。</summary>
    [Fact]
    public async Task SendListAsync_元素畸形_回落null且不抛()
    {
        // members 声明为 List<TeamMember>，喂一个字符串 —— 反序列化必然失败
        var list = await Client(Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":[{\"members\":\"not-a-list\"}]}"))
            .SendListAsync<Team>(HttpMethod.Get, "/api/team/list");

        Assert.Null(list);   // 旧行为：记日志后回落 null；若异常外溢本用例会直接失败
    }

    [Fact]
    public async Task SendObjectAsync_正常对象_映射成功()
    {
        var team = await Client(Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":{\"id\":\"9\",\"name\":\"t\"}}"))
            .SendObjectAsync<Team>(HttpMethod.Post, "/api/team/create");

        Assert.NotNull(team);
        Assert.Equal("9", team!.Id);
    }

    [Fact]
    public async Task SendObjectAsync_畸形对象_回落null且不抛()
    {
        var team = await Client(Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":{\"members\":\"not-a-list\"}}"))
            .SendObjectAsync<Team>(HttpMethod.Post, "/api/team/create");

        Assert.Null(team);
    }

    [Fact]
    public async Task SendMappedAsync_映射抛异常_回落fallback()
    {
        var v = await Client(Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":{\"a\":1}}"))
            .SendMappedAsync<string?>(
                HttpMethod.Get, "/api/x",
                data => data!["missing"]!.Value<string>(),   // 取不存在的字段 → 抛
                "fallback");

        Assert.Equal("fallback", v);
    }

    [Fact]
    public async Task SendMappedAsync_正常_返回映射值()
    {
        var v = await Client(Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":{\"friendCode\":\"AB12\"}}"))
            .SendMappedAsync<string?>(
                HttpMethod.Get, "/api/friend/myCode",
                data => data?["friendCode"]?.Value<string>(),
                null);

        Assert.Equal("AB12", v);
    }

    // ---------- LastAuthFailed 状态机 ----------

    [Fact]
    public async Task HTTP401_置认证标记()
    {
        var c = Client(Resp(HttpStatusCode.Unauthorized, ""));
        await c.SendAsync(HttpMethod.Get, "/api/x");

        Assert.True(c.LastAuthFailed);
    }

    [Fact]
    public async Task 认证失败后再遇非认证HTTP错误_标记保持不变()
    {
        var c = Client(
            Resp(HttpStatusCode.Unauthorized, ""),
            Resp(HttpStatusCode.InternalServerError, "{}"));

        await c.SendAsync(HttpMethod.Get, "/api/x");
        Assert.True(c.LastAuthFailed);

        await c.SendAsync(HttpMethod.Get, "/api/x");
        Assert.True(c.LastAuthFailed);   // 非认证类错误不改写标记
    }

    [Fact]
    public async Task 认证失败后下次业务成功_标记被复位()
    {
        var c = Client(
            Resp(HttpStatusCode.Unauthorized, ""),
            Resp(HttpStatusCode.OK, "{\"code\":200,\"data\":null}"));

        await c.SendAsync(HttpMethod.Get, "/api/x");
        Assert.True(c.LastAuthFailed);

        await c.SendAsync(HttpMethod.Get, "/api/x");
        Assert.False(c.LastAuthFailed);   // HTTP 成功且业务非认证失败 → 复位
    }

    // ---------- 传输与解析失败 ----------

    [Fact]
    public async Task 响应体非JSON_落成传输失败且不抛()
    {
        var c = Client(Resp(HttpStatusCode.OK, "<html>not json</html>"));
        var r = await c.SendAsync(HttpMethod.Get, "/api/x");

        Assert.True(r.TransportFailed);
        Assert.Null(r.Data);
        Assert.False(r.Ok);
    }
}
