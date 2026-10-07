using System.Net;
using Newtonsoft.Json.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// BackendApiClient.ParseEnvelope 单测（#384）：后端信封语义的逐分支钉死。
/// 走纯函数而不是真发请求 —— 网络路径在单测里无法穷举，而全部分支判断都集中在这个函数里。
/// 三条不变量是本组用例的主轴：<c>Ok</c> 只在 HTTP 成功且 code==200 时为真；
/// 认证失败（HTTP 401/403 或业务 code 401/403）必须置标记；HTTP 成功且业务非认证失败必须复位标记。
/// </summary>
public class BackendApiClientTests
{
    private const string OkBody = "{\"code\":200,\"msg\":\"ok\",\"data\":[{\"id\":1}]}";

    // ---------- 业务成功 ----------

    [Fact]
    public void 业务成功_Ok为真且取到data与msg()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, OkBody);

        Assert.True(r.Ok);
        Assert.Equal("ok", r.Msg);
        Assert.NotNull(r.Data);
        Assert.Single((JArray)r.Data!);
    }

    [Fact]
    public void 业务成功_复位认证标记()
        => Assert.False(BackendApiClient.ParseEnvelope(HttpStatusCode.OK, OkBody).AuthFlag);

    [Fact]
    public void 业务成功但无data_data为null()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "{\"code\":200}");

        Assert.True(r.Ok);
        Assert.Null(r.Data);
        Assert.Equal("", r.Msg);
    }

    // ---------- 业务层认证失败：HTTP 200 包着 code 401/403（后端确实这么干过） ----------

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

    // ---------- HTTP 层认证失败 ----------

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

    // ---------- 非认证类失败 ----------

    [Fact]
    public void 业务码非200非认证_不Ok但复位标记并保留msg()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "{\"code\":500,\"msg\":\"服务器开小差\"}");

        Assert.False(r.Ok);
        Assert.False(r.AuthFlag);          // 复位：这一次不是认证问题
        Assert.Equal("服务器开小差", r.Msg);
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

    // ---------- 响应体不可解析：按传输失败处理，由调用方回落 ----------

    [Fact]
    public void 响应体非JSON_抛出_交由调用方按传输失败处理()
        => Assert.ThrowsAny<System.Exception>(
            () => BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "<html>502 Bad Gateway</html>"));

    // ---------- data 原样透传（不做类型假设） ----------

    [Fact]
    public void data是对象_原样返回不被包装()
    {
        var r = BackendApiClient.ParseEnvelope(HttpStatusCode.OK, "{\"code\":200,\"data\":{\"friendCode\":\"AB12\"}}");

        Assert.Equal("AB12", r.Data?["friendCode"]?.Value<string>());
    }
}
