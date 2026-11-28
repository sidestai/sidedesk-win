using System.Collections.Generic;
using System.Text;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// HttpProtocol：HTTP/1.1 请求头解析与响应构造的纯函数（自实现回环传输层，见 LoopbackHttpListener）。
/// </summary>
public class HttpProtocolTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static HttpParseStatus Parse(string text, out HttpRequestHead head, out int headLength)
        => HttpProtocol.TryParseRequestHead(Bytes(text), Bytes(text).Length, out head, out headLength, out _);

    [Fact]
    public void TryParseRequestHead_解析请求行与头字段()
    {
        const string raw = "GET /status?x=1 HTTP/1.1\r\nHost: 127.0.0.1:19195\r\nAccept: */*\r\n\r\n";

        var status = Parse(raw, out var head, out int headLength);

        Assert.Equal(HttpParseStatus.Ok, status);
        Assert.Equal("GET", head.Method);
        Assert.Equal("/status?x=1", head.Target);
        Assert.Equal("HTTP/1.1", head.Version);
        Assert.Equal(Bytes(raw).Length, headLength);
        Assert.Equal("127.0.0.1:19195", head.Header("Host"));
    }

    [Fact]
    public void TryParseRequestHead_头字段名大小写不敏感()
    {
        Parse("POST /x HTTP/1.1\r\ncontent-length: 7\r\n\r\n", out var head, out _);
        Assert.Equal("7", head.Header("Content-Length"));
        Assert.Equal(7, head.ContentLength);
    }

    [Fact]
    public void TryParseRequestHead_数据不足返回NeedMore()
    {
        // 缺结尾空行：还要等下一个 TCP 分段
        var status = Parse("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n", out _, out _);
        Assert.Equal(HttpParseStatus.NeedMore, status);
    }

    [Fact]
    public void TryParseRequestHead_请求行字段不足视为协议错误()
    {
        var status = Parse("GET\r\nHost: 127.0.0.1\r\n\r\n", out _, out _);
        Assert.Equal(HttpParseStatus.Error, status);
    }

    [Fact]
    public void TryParseRequestHead_重复头字段以逗号合并()
    {
        Parse("GET / HTTP/1.1\r\nX-A: 1\r\nX-A: 2\r\n\r\n", out var head, out _);
        Assert.Equal("1, 2", head.Header("X-A"));
    }

    [Fact]
    public void TryParseRequestHead_非法头行被跳过而非致命()
    {
        var status = Parse("GET / HTTP/1.1\r\n这一行没有冒号\r\nHost: h\r\n\r\n", out var head, out _);
        Assert.Equal(HttpParseStatus.Ok, status);
        Assert.Equal("h", head.Header("Host"));
    }

    [Fact]
    public void ContentLength_缺失或非法一律按零()
    {
        Parse("GET / HTTP/1.1\r\nHost: h\r\n\r\n", out var missing, out _);
        Parse("GET / HTTP/1.1\r\nContent-Length: abc\r\n\r\n", out var invalid, out _);
        Parse("GET / HTTP/1.1\r\nContent-Length: 0\r\n\r\n", out var zero, out _);

        Assert.Equal(0, missing.ContentLength);
        Assert.Equal(0, invalid.ContentLength);
        Assert.Equal(0, zero.ContentLength);
    }

    [Fact]
    public void ParseQuery_解码百分号与加号()
    {
        var query = HttpProtocol.ParseQuery("?a=1&b=hello%20world&c=x+y");
        Assert.Equal("1", query["a"]);
        Assert.Equal("hello world", query["b"]);
        Assert.Equal("x y", query["c"]);
    }

    [Fact]
    public void ParseQuery_无值键与空串()
    {
        Assert.Equal("", HttpProtocol.ParseQuery("flag").Get("flag"));
        Assert.Empty(HttpProtocol.ParseQuery(""));
        Assert.Empty(HttpProtocol.ParseQuery(null));
    }

    [Fact]
    public void ParseQuery_缺键返回null()
    {
        Assert.Null(HttpProtocol.ParseQuery("a=1")["missing"]);
    }

    [Fact]
    public void EncodeChunk_长度行与结尾CRLF()
    {
        var chunk = HttpProtocol.EncodeChunk(Bytes("abc"));
        Assert.Equal("3\r\nabc\r\n", Encoding.ASCII.GetString(chunk));
    }

    [Fact]
    public void EncodeChunk_长度用十六进制()
    {
        var chunk = HttpProtocol.EncodeChunk(new byte[26]);
        Assert.StartsWith("1a\r\n", Encoding.ASCII.GetString(chunk));
    }

    [Fact]
    public void ChunkTerminator_为零长度终止块()
    {
        Assert.Equal("0\r\n\r\n", Encoding.ASCII.GetString(HttpProtocol.ChunkTerminator));
    }

    [Fact]
    public void BuildResponseHead_带ContentLength与自定义头()
    {
        var head = Encoding.ASCII.GetString(HttpProtocol.BuildResponseHead(200, "application/json; charset=utf-8", 5, false,
            new[] { new KeyValuePair<string, string>("Access-Control-Allow-Origin", "*") }));

        Assert.StartsWith("HTTP/1.1 200 OK\r\n", head);
        Assert.Contains("Content-Type: application/json; charset=utf-8\r\n", head);
        Assert.Contains("Content-Length: 5\r\n", head);
        Assert.Contains("Access-Control-Allow-Origin: *\r\n", head);
        Assert.Contains("Connection: close\r\n", head);
        Assert.EndsWith("\r\n\r\n", head);
    }

    [Fact]
    public void BuildResponseHead_chunked用TransferEncoding且无ContentLength()
    {
        var head = Encoding.ASCII.GetString(HttpProtocol.BuildResponseHead(200, "text/event-stream", -1, true, null));

        Assert.Contains("Transfer-Encoding: chunked\r\n", head);
        Assert.DoesNotContain("Content-Length", head);
    }

    [Fact]
    public void BuildResponseHead_204不带ContentLength()
    {
        var head = Encoding.ASCII.GetString(HttpProtocol.BuildResponseHead(204, null, -1, false, null));
        Assert.DoesNotContain("Content-Length", head);
    }

    [Fact]
    public void ReasonPhrase_未登记状态码为空串()
    {
        Assert.Equal("Not Found", HttpProtocol.ReasonPhrase(404));
        Assert.Equal("", HttpProtocol.ReasonPhrase(418));
    }
}
